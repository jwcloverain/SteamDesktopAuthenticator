#if !ANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.Windows.Input;

namespace SdaNext;

internal sealed partial class MainWindow : Window
{
    private readonly IClassicDesktopStyleApplicationLifetime desktop;
    private readonly AuthenticatorView view;
    private readonly NativeMenuItem trayAccountSelector;
    private readonly NativeMenu trayAccounts;
    private bool silent;

    static MainWindow()
    {
        if (OperatingSystem.IsWindows())
            WindowOpenedEvent.AddClassHandler<Window>((window, _) => WindowsTrayMenu.Configure(window));
    }

    public MainWindow(IClassicDesktopStyleApplicationLifetime desktop, LaunchOptions options)
    {
        this.desktop = desktop;
        silent = options.Silent;
        AvaloniaXamlLoader.Load(this);
        view = new AuthenticatorView(options.EncryptionKey);
        this.FindControl<ContentControl>("AppView")!.Content = view;

        var tray = new TrayIcon { Icon = Icon, ToolTipText = Title, IsVisible = true };
        var menu = new NativeMenu();
        tray.Menu = menu;
        tray.Clicked += (_, _) => Restore();
        menu.Items.Add(MenuItem("打开窗口", Restore));
        menu.Items.Add(MenuItem("复制验证码", async () => await view.CopyCode()));
        menu.Items.Add(MenuItem("交易确认", async () => { Restore(); await view.Navigate("Trades"); }));
        menu.Items.Add(MenuItem("登录请求", async () => { Restore(); await view.Navigate("Logins"); }));
        trayAccounts = new NativeMenu();
        trayAccountSelector = new NativeMenuItem("选择账号") { Menu = trayAccounts, IsEnabled = false };
        menu.Items.Add(trayAccountSelector);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(MenuItem("退出", () => desktop.Shutdown()));
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });

        view.AccountsChanged += UpdateTrayAccounts;
        view.AttentionRequested += (_, _) => Restore();
        Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (silent && !view.NeedsAttention)
            {
                if (AuthenticatorView.SupportsCloseToTray) Hide();
                else WindowState = WindowState.Minimized;
            }
            silent = false;
        });
        Closed += (_, _) => tray.Dispose();
    }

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
                var item = MenuItem(account.Account.AccountName, () => view.SelectAccount(account));
                item.ToggleType = MenuItemToggleType.Radio;
                item.CommandParameter = account;
                trayAccounts.Items.Add(item);
            }
        }
        foreach (var item in existing)
            item.IsChecked = ReferenceEquals(item.CommandParameter, view.CurrentAccount);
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
            AuthenticatorView.SupportsCloseToTray && view.CloseToTray)
        {
            e.Cancel = true;
            Hide();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
            view?.UpdateCodeTimer();
    }

}
#endif
