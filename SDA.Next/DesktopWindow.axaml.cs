#if !ANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System.Windows.Input;

namespace SdaNext;

internal sealed partial class MainWindow : Window
{
    private readonly AuthenticatorView view;
    private readonly NativeMenuItem trayAccountSelector;
    private readonly NativeMenu trayAccounts;
    private readonly WindowsTrayIcon? windowsTray;
    private DispatcherTimer? releaseMemoryTimer;
    private bool silent;

    public MainWindow(IClassicDesktopStyleApplicationLifetime desktop, LaunchOptions options)
    {
        silent = options.Silent;
        AvaloniaXamlLoader.Load(this);
        view = new AuthenticatorView(options.EncryptionKey);
        this.FindControl<ContentControl>("AppView")!.Content = view;

        var menu = new NativeMenu();
        menu.Items.Add(MenuItem("打开窗口", Restore));
        menu.Items.Add(MenuItem("复制验证码", async () => await view.CopyCode()));
        menu.Items.Add(MenuItem("交易确认", async () => { Restore(); await view.Navigate("Trades"); }));
        menu.Items.Add(MenuItem("登录请求", async () => { Restore(); await view.Navigate("Logins"); }));
        trayAccounts = new NativeMenu();
        trayAccountSelector = new NativeMenuItem("选择账号") { Menu = trayAccounts, IsEnabled = false };
        menu.Items.Add(trayAccountSelector);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(MenuItem("退出", () => desktop.Shutdown()));
        if (OperatingSystem.IsWindows())
        {
            if (TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
            {
                windowsTray = new WindowsTrayIcon(this, handle.Handle, menu, Restore, view.RefreshSelectedRequests);
                Closed += (_, _) => windowsTray.Dispose();
            }
        }
        else
        {
            var tray = new TrayIcon { Icon = Icon, ToolTipText = Title, Menu = menu, IsVisible = true };
            tray.Clicked += (_, _) => Restore();
            TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });
            Closed += (_, _) => tray.Dispose();
        }

        view.AccountsChanged += UpdateTrayAccounts;
        view.AttentionRequested += (_, _) => Restore();
        Closed += (_, _) => releaseMemoryTimer?.Stop();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (silent && !view.NeedsAttention)
            {
                if (CanHideToTray) Hide();
                else WindowState = WindowState.Minimized;
            }
            silent = false;
        });
    }

    private bool CanHideToTray => OperatingSystem.IsWindows()
        ? windowsTray?.IsRegistered == true
        : AuthenticatorView.SupportsCloseToTray;

    private static NativeMenuItem MenuItem(string title, Action action) =>
        new(title) { Command = new TrayCommand(action) };

    private sealed class TrayCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }

    private void UpdateTrayAccounts(object? sender, EventArgs args)
    {
        var existing = trayAccounts.Items.OfType<NativeMenuItem>();
        if (!existing.Select(item => item.CommandParameter).SequenceEqual(view.StoredAccounts))
        {
            trayAccounts.Items.Clear();
            foreach (var account in view.StoredAccounts)
            {
                var item = MenuItem(account.Account.AccountName,
                    () => view.SelectAccount(account, refreshRequests: !OperatingSystem.IsWindows()));
                item.ToggleType = MenuItemToggleType.Radio;
                item.CommandParameter = account;
                trayAccounts.Items.Add(item);
            }
        }
        foreach (var item in existing)
            if (item.IsChecked && !ReferenceEquals(item.CommandParameter, view.CurrentAccount)) item.IsChecked = false;
        var selectedItem = existing.FirstOrDefault(item => ReferenceEquals(item.CommandParameter, view.CurrentAccount));
        if (selectedItem != null) selectedItem.IsChecked = true;
        trayAccountSelector.IsEnabled = trayAccounts.Items.Count > 0;
    }

    private void Restore()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && e.CloseReason == WindowCloseReason.WindowClosing && !e.IsProgrammatic &&
            CanHideToTray && view.CloseToTray)
        {
            e.Cancel = true;
            Hide();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
        {
            view?.UpdateCodeTimer();
            if (!OperatingSystem.IsWindows() || view == null) return;

            releaseMemoryTimer?.Stop();
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                releaseMemoryTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background,
                    (_, _) =>
                    {
                        releaseMemoryTimer!.Stop();
                        // Return unused managed heap memory after the window has settled in the background.
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    });
                releaseMemoryTimer.Start();
            }
        }
    }

}
#endif
