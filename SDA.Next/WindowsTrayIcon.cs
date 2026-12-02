#if !ANDROID
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace SdaNext;

internal sealed class WindowsTrayIcon : IDisposable
{
    private const uint WindowNull = 0x0000;
    private const uint WindowContextMenu = 0x007B;
    private const uint WindowGetIcon = 0x007F;
    private const uint WindowKeyDown = 0x0100;
    private const uint WindowInitMenuPopup = 0x0117;
    private const uint WindowMenuSelect = 0x011F;
    private const uint WindowUninitMenuPopup = 0x0125;
    private const uint LeftButtonUp = 0x0202;
    private const uint RightButtonUp = 0x0205;
    private const uint IconSelected = 0x0400;
    private const uint IconKeyboardSelected = 0x0401;
    private const uint TrayCallback = 0x8001;
    private const uint IconId = 1;
    private const uint AddIcon = 0;
    private const uint DeleteIcon = 2;
    private const uint SetIconVersion = 4;
    private const uint NotifyVersion4 = 4;
    private const uint IconMessage = 0x01;
    private const uint IconImage = 0x02;
    private const uint IconTooltip = 0x04;
    private const uint ShowTooltip = 0x80;
    private const uint MenuDisabled = 0x01;
    private const uint MenuChecked = 0x08;
    private const uint MenuPopup = 0x10;
    private const uint MenuSeparator = 0x0800;
    private const uint AllowRightButton = 0x0002;
    private const uint ReturnMenuCommand = 0x0100;
    private const uint NonCommandMenuFlags = MenuDisabled | 0x02 | MenuPopup | MenuSeparator;
    private const int MessageFilterHook = -1;
    private const int MenuMessage = 2;
    private const int EnterKey = 0x0D;
    private const uint RedrawImmediately = 0x0101;

    private readonly Window owner;
    private readonly nint window;
    private readonly NativeMenu menu;
    private readonly Action restore;
    private readonly Action refreshRequests;
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyIconData data;
    private bool version4;
    private bool menuOpen;
    private bool disposed;
    private uint highlightedCommand;
    private nint highlightedMenu;
    private nint activePopup;
    private bool accountChangedInMenu;

    private sealed record MenuCommand(NativeMenuItem Item, nint Menu);

    internal bool IsRegistered { get; private set; }

    internal WindowsTrayIcon(Window owner, nint window, NativeMenu menu, Action restore, Action refreshRequests)
    {
        this.owner = owner;
        this.window = window;
        this.menu = menu;
        this.restore = restore;
        this.refreshRequests = refreshRequests;
        var icon = SendMessage(window, WindowGetIcon, 0, 0);
        if (icon == 0) icon = SendMessage(window, WindowGetIcon, 1, 0);
        data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(),
            Window = window,
            Id = IconId,
            Flags = IconMessage | IconImage | IconTooltip | ShowTooltip,
            CallbackMessage = TrayCallback,
            Icon = icon == 0 ? 0 : CopyIcon(icon),
            Tooltip = owner.Title ?? "",
            Info = "",
            InfoTitle = ""
        };
        Win32Properties.AddWndProcHookCallback(owner, HandleWindowMessage);
        RegisterIcon();
    }

    private void RegisterIcon()
    {
        IsRegistered = data.Icon != 0 && ShellNotifyIcon(AddIcon, ref data);
        data.Version = NotifyVersion4;
        version4 = IsRegistered && ShellNotifyIcon(SetIconVersion, ref data);
    }

    private nint HandleWindowMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (menuOpen && message == WindowInitMenuPopup) activePopup = wParam;
        if (menuOpen && message == WindowUninitMenuPopup && activePopup == wParam) activePopup = 0;
        if (message == WindowMenuSelect && menuOpen)
        {
            var selection = unchecked((uint)(long)wParam);
            highlightedCommand = ((selection >> 16) & NonCommandMenuFlags) == 0 ? selection & 0xffff : 0;
            highlightedMenu = lParam;
            return 0;
        }
        if (message == taskbarCreated && taskbarCreated != 0)
        {
            RegisterIcon();
            return 0;
        }
        if (message != TrayCallback) return 0;

        handled = true;
        uint notification = unchecked((uint)(long)lParam);
        var code = version4 ? notification & 0xffff : notification;
        if (code == (version4 ? WindowContextMenu : RightButtonUp))
        {
            var point = default(Point);
            if (version4)
            {
                var coordinates = unchecked((uint)(long)wParam);
                point.X = (short)coordinates;
                point.Y = (short)(coordinates >> 16);
            }
            if ((version4 && (point.X != -1 || point.Y != -1)) || GetCursorPos(out point))
                Dispatcher.UIThread.Post(() => ShowMenu(point));
        }
        else if (version4 ? code is IconSelected or IconKeyboardSelected : code == LeftButtonUp)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!disposed) restore();
            });
        }
        return 0;
    }

    private void ShowMenu(Point point)
    {
        if (disposed || menuOpen) return;
        var commands = new List<MenuCommand>();
        nint popup = BuildMenu(menu, commands);
        if (popup == 0) return;

        uint command;
        menuOpen = true;
        HookProc filter = (code, wParam, lParam) =>
            FilterMenuMessage(code, wParam, lParam, commands);
        nint hook = SetWindowsHookEx(MessageFilterHook, filter, 0, GetCurrentThreadId());
        try
        {
            // Windows dismisses a notification-area menu on an outside click when its owner is foreground.
            SetForegroundWindow(window);
            command = TrackPopupMenuEx(popup, AllowRightButton | ReturnMenuCommand,
                point.X, point.Y, window, 0);
            PostMessage(window, WindowNull, 0, 0);
        }
        finally
        {
            if (hook != 0) UnhookWindowsHookEx(hook);
            GC.KeepAlive(filter);
            DestroyMenu(popup);
            menuOpen = false;
            highlightedCommand = 0;
            highlightedMenu = 0;
            activePopup = 0;
        }

        if (!disposed && command > 0 && command <= commands.Count)
        {
            var item = commands[(int)command - 1].Item;
            if (item.Command?.CanExecute(item.CommandParameter) == true)
            {
                bool wasChecked = item.IsChecked;
                item.Command.Execute(item.CommandParameter);
                accountChangedInMenu |= item.ToggleType == MenuItemToggleType.Radio && !wasChecked && item.IsChecked;
            }
        }
        if (accountChangedInMenu)
        {
            accountChangedInMenu = false;
            if (!disposed) refreshRequests();
        }
    }

    private nint FilterMenuMessage(int code, nint wParam, nint lParam, List<MenuCommand> commands)
    {
        if (code != MenuMessage) return CallNextHookEx(0, code, wParam, lParam);

        var message = Marshal.PtrToStructure<Message>(lParam);
        uint command = 0;
        nint popup = 0;
        int clickedPosition = -1;
        if (message.Id == WindowKeyDown && message.WParam == EnterKey)
        {
            command = highlightedCommand;
            popup = highlightedMenu;
        }
        else if (activePopup != 0 && message.Id is LeftButtonUp or RightButtonUp)
        {
            popup = activePopup;
            clickedPosition = MenuItemFromPoint(window, popup, message.Cursor);
            if (clickedPosition >= 0) command = GetMenuItemId(popup, clickedPosition);
        }
        if (command == 0 || command > commands.Count) return CallNextHookEx(0, code, wParam, lParam);

        var selected = commands[(int)command - 1];
        if (selected.Menu != popup || selected.Item.ToggleType != MenuItemToggleType.Radio || !selected.Item.IsEnabled ||
            selected.Item.Command?.CanExecute(selected.Item.CommandParameter) != true)
            return CallNextHookEx(0, code, wParam, lParam);

        // Consume the activation before Windows dismisses the menu for a command.
        if (selected.Item.IsChecked) return 1;
        selected.Item.Command.Execute(selected.Item.CommandParameter);
        if (!selected.Item.IsChecked) return 1;
        accountChangedInMenu = true;

        if (CheckRadioGroup(popup, commands, command) &&
            GetMenuItemRect(window, popup, (uint)(clickedPosition >= 0 ? clickedPosition : 0), out var rect))
        {
            var popupWindow = WindowFromPoint(new Point { X = rect.Left + 2, Y = rect.Top + 2 });
            if (popupWindow != window && GetWindowThreadProcessId(popupWindow, 0) == GetCurrentThreadId())
                RedrawWindow(popupWindow, 0, 0, RedrawImmediately);
        }
        return 1;
    }

    private static bool CheckRadioGroup(nint popup, List<MenuCommand> commands, uint command)
    {
        bool InGroup(MenuCommand entry) => entry.Menu == popup && entry.Item.ToggleType == MenuItemToggleType.Radio;
        uint first = (uint)(commands.FindIndex(InGroup) + 1);
        uint last = (uint)(commands.FindLastIndex(InGroup) + 1);
        return CheckMenuRadioItem(popup, first, last, command, 0);
    }

    private static nint BuildMenu(NativeMenu source, List<MenuCommand> commands)
    {
        nint popup = CreatePopupMenu();
        if (popup == 0) return 0;

        foreach (var entry in source.Items)
        {
            if (entry is NativeMenuItemSeparator)
            {
                if (AppendMenu(popup, MenuSeparator, 0, null)) continue;
            }
            else if (entry is NativeMenuItem { IsVisible: true } item)
            {
                uint flags = item.IsEnabled ? 0 : MenuDisabled;
                var title = (item.Header ?? "").Replace("&", "&&", StringComparison.Ordinal);
                if (item.Menu is { } submenu)
                {
                    nint child = BuildMenu(submenu, commands);
                    if (child != 0)
                    {
                        if (AppendMenu(popup, flags | MenuPopup, (nuint)child, title)) continue;
                        DestroyMenu(child);
                    }
                }
                else
                {
                    commands.Add(new MenuCommand(item, popup));
                    if (AppendMenu(popup, flags | (item.IsChecked ? MenuChecked : 0),
                        (nuint)commands.Count, title)) continue;
                }
            }
            else continue;

            DestroyMenu(popup);
            return 0;
        }
        var checkedRadio = commands.FindIndex(entry => entry.Menu == popup &&
            entry.Item.ToggleType == MenuItemToggleType.Radio && entry.Item.IsChecked);
        if (checkedRadio >= 0)
            CheckRadioGroup(popup, commands, (uint)(checkedRadio + 1));
        return popup;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (menuOpen) EndMenu();
        Win32Properties.RemoveWndProcHookCallback(owner, HandleWindowMessage);
        if (IsRegistered) ShellNotifyIcon(DeleteIcon, ref data);
        IsRegistered = false;
        if (data.Icon != 0) DestroyIcon(data.Icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid ItemGuid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public Point Cursor;
        public uint Private;
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int MenuItemFromPoint(nint owner, nint menu, Point point);

    [DllImport("user32.dll", EntryPoint = "GetMenuItemID")]
    private static extern uint GetMenuItemId(nint menu, int position);

    [DllImport("user32.dll")]
    private static extern bool CheckMenuRadioItem(nint menu, uint first, uint last, uint item, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMenuItemRect(nint owner, nint menu, uint item, out Rect rect);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, nint processId);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint CopyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint item, string? text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);

    [DllImport("user32.dll")]
    private static extern bool EndMenu();
}
#endif
