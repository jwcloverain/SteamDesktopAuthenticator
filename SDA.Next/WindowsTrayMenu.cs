#if !ANDROID
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Material3.Avalonia.Attached.Controls;

namespace SdaNext;

internal static class WindowsTrayMenu
{
    private const uint MouseActivate = 0x0021;
    private const int DoNotActivate = 3;
    private const uint NoActivateStyle = 0x08000000;
    private static Window? openMenu;

    internal static void Configure(Window window)
    {
        // Avalonia assigns the cursor position and the tray menu items before opening this window.
        if (window.Name?.StartsWith("AvaloniaTrayPopupRoot_", StringComparison.Ordinal) != true ||
            window.Content is not MenuFlyoutPresenter { ItemsSource: IEnumerable<NativeMenuItemBase> items })
            return;

        openMenu?.Close();
        openMenu = window;

        var anchor = window.Position;
        var screen = window.Screens.ScreenFromPoint(anchor);
        var expandUpward = screen != null && anchor.Y > screen.WorkingArea.Y + screen.WorkingArea.Height / 2;
        var foreground = GetForegroundWindow();
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Topmost = true;
        Win32Properties.AddWindowStylesCallback(window, (style, extendedStyle) => (style, extendedStyle | NoActivateStyle));
        Win32Properties.AddWndProcHookCallback(window, PreventMouseActivation);
        window.Content = BuildMenu(window, items, screen == null ? 440 : screen.WorkingArea.Height / screen.Scaling,
            expandUpward);

        void PositionMenu()
        {
            if (screen == null) return;
            var size = PixelSize.FromSize(window.Bounds.Size, screen.Scaling);
            if (size.Width == 0 || size.Height == 0) return;
            var position = GetPosition(anchor, screen.WorkingArea, size, screen.Scaling);
            if (window.Position != position) window.Position = position;
        }

        // A non-activating window cannot use Deactivated to dismiss an outside click.
        var dismiss = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        bool mouseWasDown = IsMouseButtonDown();
        dismiss.Tick += (_, _) =>
        {
            bool mouseDown = IsMouseButtonDown();
            bool clickedOutside = mouseDown && !mouseWasDown && GetCursorPos(out var cursor) &&
                !new Rect(window.ClientSize).Contains(window.PointToClient(new PixelPoint(cursor.X, cursor.Y)));
            mouseWasDown = mouseDown;
            if (clickedOutside || GetForegroundWindow() != foreground) window.Close();
        };
        window.Closed += (_, _) =>
        {
            dismiss.Stop();
            if (openMenu == window) openMenu = null;
        };
        window.Opened += (_, _) =>
        {
            PositionMenu();
            window.LayoutUpdated += (_, _) => PositionMenu();
            dismiss.Start();
        };
    }

    private static MenuFlyoutPresenter BuildMenu(Window window, IEnumerable<NativeMenuItemBase> items,
        double availableHeight, bool expandUpward)
    {
        var menu = new MenuFlyoutPresenter { MaxHeight = Math.Min(460, availableHeight) };
        foreach (var item in items)
        {
            if (item is NativeMenuItemSeparator)
                menu.Items.Add(new Separator());
            else if (item is NativeMenuItem { IsVisible: true } action)
            {
                if (action.Menu is { } submenu)
                {
                    var accounts = submenu.Items.OfType<NativeMenuItem>().Where(entry => entry.IsVisible)
                        .Select(entry => CreateAction(window, entry, keepOpen: true)).ToArray();
                    var toggle = new MenuItem
                    {
                        Header = action.Header,
                        IsEnabled = action.IsEnabled && accounts.Length > 0,
                        StaysOpenOnClick = true
                    };
                    MenuAssist.SetTrailingText(toggle, "▸");
                    bool expanded = false;
                    toggle.Click += (_, _) =>
                    {
                        expanded = !expanded;
                        foreach (var account in accounts)
                            account.IsVisible = expanded;
                        MenuAssist.SetTrailingText(toggle, expanded ? expandUpward ? "▴" : "▾" : "▸");
                    };
                    if (!expandUpward) menu.Items.Add(toggle);
                    foreach (var account in accounts)
                    {
                        account.IsVisible = false;
                        menu.Items.Add(account);
                    }
                    if (expandUpward) menu.Items.Add(toggle);
                }
                else
                    menu.Items.Add(CreateAction(window, action));
            }
        }
        return menu;
    }

    private static MenuItem CreateAction(Window window, NativeMenuItem item, bool keepOpen = false)
    {
        var row = new MenuItem
        {
            Header = item.ToggleType == MenuItemToggleType.Radio
                ? new TextBlock { Text = item.Header, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190 }
                : item.Header,
            IsEnabled = item.IsEnabled,
            ToggleType = item.ToggleType,
            StaysOpenOnClick = keepOpen
        };
        if (keepOpen) row.Bind(MenuItem.IsCheckedProperty, item.GetObservable(NativeMenuItem.IsCheckedProperty));
        row.Click += (_, _) =>
        {
            if (!row.IsEnabled || item.Command?.CanExecute(item.CommandParameter) != true) return;
            if (!keepOpen) window.Close();
            item.Command.Execute(item.CommandParameter);
            if (keepOpen) row.SetCurrentValue(MenuItem.IsCheckedProperty, item.IsChecked);
        };
        if (item.Header is { Length: > 18 } title) ToolTip.SetTip(row, title);
        return row;
    }

    private static PixelPoint GetPosition(PixelPoint anchor, PixelRect area, PixelSize size, double scaling)
    {
        int gap = (int)Math.Ceiling(4 * scaling);
        int above = anchor.Y - size.Height - gap;
        int below = anchor.Y + gap;
        int y = above >= area.Y || below + size.Height > area.Bottom ? above : below;
        return new PixelPoint(
            Math.Clamp(anchor.X, area.X, Math.Max(area.X, area.Right - size.Width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - size.Height)));
    }

    private static nint PreventMouseActivation(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != MouseActivate) return 0;
        handled = true;
        return DoNotActivate;
    }

    private static bool IsMouseButtonDown() =>
        GetAsyncKeyState(0x01) < 0 || GetAsyncKeyState(0x02) < 0 || GetAsyncKeyState(0x04) < 0;

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }
}
#endif
