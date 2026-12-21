using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Newtonsoft.Json;
using SteamAuth;
using StoredAccount = SdaNext.AccountStore.StoredAccount;

namespace SdaNext;

public partial class AuthenticatorView : UserControl
{
    private readonly AccountStore store = new(AccountStore.DefaultDirectory);
    private readonly DispatcherTimer codeTimer = new();
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private string? launchKey;
    private bool initialized;
    private bool libraryReady;
    private bool busy;
    private bool syncingSelection;
    private bool refreshRequestsAfterOperation;
    private bool narrow;
    private bool singleColumn;
    private bool timeSyncStarted;
    private int? lastSwipeId;
    private long offset;
    private string page = "Accounts";
    private StoredAccount? selected;
    private SteamGuardAccount? displayedCodeAccount;
    private long displayedCodePeriod;
    private SettingsView? SettingsPanel => SettingsPage.Content as SettingsView;

    public AuthenticatorView() : this(null) { }

    internal AuthenticatorView(string? launchKey)
    {
        this.launchKey = launchKey;
        InitializeComponent();
        if (OperatingSystem.IsAndroid())
        {
            TopLevel.SetAutoSafeAreaPadding(this, true);
            ScanQr.Content = "扫描二维码";
            PageScroll.GestureRecognizers.Add(new SwipeGestureRecognizer
            {
                CanHorizontallySwipe = true,
                CanVerticallySwipe = false,
                Threshold = 48
            });
            PageScroll.AddHandler(SwipeGestureEvent, SwipePage);
        }
        ActualThemeVariantChanged += (_, _) => UpdatePaletteAvailability();
        Accounts.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<StoredAccount>((item, _) =>
            item == null ? null : new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 9,
                Children =
                {
                    new Border
                    {
                        Classes = { "badge" }, Width = 29, Height = 29, CornerRadius = new CornerRadius(8),
                        Child = new PathIcon { Data = Resource<Geometry>("PersonIcon"), Width = 15, Height = 15 }
                    },
                    new TextBlock
                    {
                        Text = item.Account.AccountName, VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            });
        codeTimer.Tick += (_, _) => RefreshCode();
        statusTimer.Tick += (_, _) => SetStatus(null);
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
        Shell.AddHandler(KeyDownEvent, BlockBackgroundKeyInput, RoutingStrategies.Tunnel);
        Shell.AddHandler(KeyUpEvent, BlockBackgroundKeyInput, RoutingStrategies.Tunnel);
        Shell.AddHandler(TextInputEvent, BlockBackgroundKeyInput, RoutingStrategies.Tunnel);
        UpdateAccounts();
    }

    internal event EventHandler? AccountsChanged;
    internal IReadOnlyList<StoredAccount> StoredAccounts => store.Accounts;
    internal StoredAccount? CurrentAccount => selected;
    internal bool NeedsAttention => !libraryReady || store.IsLocked;
    internal static bool SupportsCloseToTray => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    internal bool CloseToTray => store.Options.CloseToTray;
    private static Version AppVersion => typeof(App).Assembly.GetName().Version ?? new Version(1, 0);
    private TopLevel Root => TopLevel.GetTopLevel(this)!;

    internal static T Resource<T>(string key) =>
        (T)Application.Current!.FindResource(key)!;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (OperatingSystem.IsAndroid() && Application.Current?.ApplicationLifetime is IActivatableLifetime lifetime)
            lifetime.Activated += ApplicationActivated;
        if (OperatingSystem.IsAndroid() && TopLevel.GetTopLevel(this) is { } topLevel)
            topLevel.BackRequested += BackRequested;
        UpdateCodeTimer();
        if (!initialized)
        {
            initialized = true;
            Dispatcher.UIThread.Post(async () => await Start());
        }
        else
        {
            RefreshCode();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (OperatingSystem.IsAndroid() && Application.Current?.ApplicationLifetime is IActivatableLifetime lifetime)
            lifetime.Activated -= ApplicationActivated;
        if (OperatingSystem.IsAndroid() && TopLevel.GetTopLevel(this) is { } topLevel)
            topLevel.BackRequested -= BackRequested;
        codeTimer.Stop();
        steamLoginCancellation?.Cancel();
        SetStatus(null);
        closeOverlay?.Invoke();
        base.OnDetachedFromVisualTree(e);
    }

    private void ApplicationActivated(object? sender, ActivatedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!this.IsAttachedToVisualTree()) return;
            ApplyLayout(Bounds.Width);
            Shell.InvalidateMeasure();
            Navigation.InvalidateMeasure();
            PageScroll.InvalidateMeasure();
            foreach (var control in Navigation.Children.OfType<Control>())
                control.InvalidateVisual();
            Shell.InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private void BackRequested(object? sender, RoutedEventArgs e)
    {
        if (closeOverlay == null && !busy && page == "Accounts") return;
        if (closeOverlay is { } close) close();
        else if (steamLoginCancellation is { } cancellation) cancellation.Cancel();
        else if (!busy) ShowPage("Accounts");
        e.Handled = true;
    }

    private async Task Start()
    {
        await Run(async () =>
        {
            try
            {
                store.Open();
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException)
            {
                if (!await Confirm("恢复账号库", "无法读取本地账号配置。是否扫描现有 maFile，并备份旧配置后重建列表？", "扫描并恢复"))
                    return;
                try
                {
                    store.RecoverManifest();
                }
                catch (Exception recoveryError) when (recoveryError is JsonException or InvalidDataException or FormatException)
                {
                    throw new InvalidDataException("无法从现有文件恢复。加密文件需要原始 manifest.json 和加密口令。");
                }
            }
            libraryReady = true;
            if (!store.Options.LoggingEnabled) AppLog.SetEnabled(false);
            if (Application.Current is App app)
                app.ApplyAppearance(store.Options.ThemeMode, store.Options.ThemeColor);

            if (store.IsEncrypted && !string.IsNullOrEmpty(launchKey))
            {
                try { store.Unlock(launchKey); }
                catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
                {
                    SetStatus("启动口令无法解锁账号库。请输入加密口令。");
                }
            }
            launchKey = null;
            UpdateAccounts();
            LoadSettings();
            if (store.FirstRun && !store.IsLocked) store.SaveSettings(store.Options);
        });
    }

    private async Task SyncSteamTime()
    {
        timeSyncStarted = true;
        try
        {
            offset = await TimeAligner.GetSteamTimeAsync() - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            RefreshCode();
        }
        catch (Exception ex)
        {
            AppLog.Error("Time sync", ex);
            // The code can still be generated using the device clock.
        }
    }

    private void ApplyLayout(double width)
    {
        bool compact = width < 640;
        if (narrow != compact)
        {
            narrow = compact;
            Shell.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 82);
            if (compact)
                Shell.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(Sidebar, compact ? 2 : 0);
            Grid.SetRowSpan(Sidebar, compact ? 1 : 2);
            Grid.SetColumnSpan(Sidebar, compact ? 2 : 1);
            if (!compact && Shell.RowDefinitions.Count == 3)
                Shell.RowDefinitions.RemoveAt(2);
            Sidebar.Padding = compact ? new Thickness(4) : new Thickness(4, 8);
            Sidebar.BorderThickness = compact ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 1, 0);
            Navigation.Columns = compact ? 0 : 1;
            Navigation.Rows = compact ? 1 : 0;
            PageBody.Margin = compact ? new Thickness(15, 19, 15, 14) : new Thickness(30, 29, 30, 18);
            StatusBar.Padding = compact ? new Thickness(15, 7) : new Thickness(30, 9, 30, 11);
            PageTitle.FontSize = compact ? 30 : 40;
            PageTitle.LineHeight = compact ? 40 : 53;
        }

        var stackCards = width < 850;
        if (singleColumn != stackCards)
        {
            singleColumn = stackCards;
            AccountOverview.ColumnDefinitions[1].Width = stackCards ? new GridLength(0) : GridLength.Star;
            Grid.SetRow(GuardCard, stackCards ? 1 : 0);
            Grid.SetColumn(GuardCard, stackCards ? 0 : 1);
            if (stackCards)
            {
                Grid.SetColumnSpan(GuardCard, 2);
                Grid.SetColumnSpan(AccountsCard, 2);
            }
            else
            {
                Grid.SetColumnSpan(GuardCard, 1);
                Grid.SetColumnSpan(AccountsCard, 1);
            }
        }
    }

    private void NavigateClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string destination }) Navigate(destination);
    }

    private void SwipePage(object? sender, SwipeGestureEventArgs e)
    {
        if (lastSwipeId == e.Id) return;
        lastSwipeId = e.Id;
        if (busy || closeOverlay != null) return;
        var tabs = Navigation.Children.OfType<Button>().Select(button => (string?)button.Tag).ToArray();
        var index = Array.IndexOf(tabs, page);
        if (index < 0) return;
        var next = e.SwipeDirection switch
        {
            SwipeDirection.Left => index + 1,
            SwipeDirection.Right => index - 1,
            _ => index
        };
        if (next == index || next < 0 || next >= tabs.Length || tabs[next] is not { } destination) return;
        e.Handled = true;
        Navigate(destination);
    }

    internal void Navigate(string destination)
    {
        if (busy || closeOverlay != null || page == destination) return;
        ShowPage(destination);
    }

    private void ShowPage(string destination)
    {
        page = destination;
        foreach (var button in Navigation.Children.OfType<Button>())
            button.Classes.Set("selected", (string?)button.Tag == page);
        AccountsPage.IsVisible = page == "Accounts";
        var wasShowingRequests = RequestsPage.IsVisible;
        RequestsPage.IsVisible = page is "Trades" or "Logins";
        if (RequestsPage.IsVisible) ResetRequestsPage();
        else if (wasShowingRequests && !RequestsPage.IsVisible) ClearRequests();
        SettingsPage.IsVisible = page == "Settings";
        if (!SettingsPage.IsVisible) SettingsPage.Content = null;
        AddAccount.IsPresented = AccountsPage.IsVisible;
        PageTitle.Text = page switch
        {
            "Trades" => "交易确认",
            "Logins" => "登录请求",
            "Settings" => "设置",
            _ => "账号"
        };
        PageScroll.Offset = default;
        SetStatus(null);
        UpdateCodeTimer();
        if (SettingsPage.IsVisible)
        {
            SettingsPage.Content ??= CreateSettingsPanel();
            LoadSettings();
        }
    }

    private void UpdateAccounts(SteamGuardAccount? preferred = null, bool clearSearch = false)
    {
        if (preferred != null) selected = store.Find(preferred);
        else if (selected != null) selected = store.Find(selected.Account);
        selected ??= store.Accounts.FirstOrDefault();

        syncingSelection = true;
        try
        {
            if (clearSearch && Search.Text?.Length > 0) Search.Text = "";
            var query = Search.Text?.Trim() ?? "";
            Regex? regex = null;
            if (query.StartsWith('~'))
            {
                try { regex = new Regex(query[1..], RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { }
            }
            var visible = store.Accounts.Where(item => Matches(item.Account.AccountName, query, regex)).ToArray();
            Accounts.ItemsSource = visible;
            Accounts.SelectedItem = visible.Contains(selected) ? selected : null;
            Accounts.IsVisible = visible.Length > 0;
            AccountEmpty.IsVisible = visible.Length == 0;
            AccountEmpty.Text = store.Accounts.Count > 0 ? "未找到匹配的账号" :
                store.IsEncrypted ? "解锁后查看账号" : "尚未添加账号";
            AccountCount.Text = store.Accounts.Count > 0 ? $"{visible.Length} / {store.Accounts.Count}" : "";
            UnlockPanel.IsVisible = libraryReady && store.IsLocked;
            AddAccount.IsEnabled = libraryReady && !store.IsLocked;
            Search.IsEnabled = store.Accounts.Count > 0;
        }
        finally { syncingSelection = false; }
        AccountSelectionUpdated();
    }

    private static bool Matches(string name, string query, Regex? regex)
    {
        if (regex == null)
            return query.StartsWith('~') || name.Contains(query, StringComparison.OrdinalIgnoreCase);
        try { return regex.IsMatch(name); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    internal void SelectAccount(StoredAccount account, bool refreshRequests)
    {
        if (busy || closeOverlay != null || ReferenceEquals(selected, account) || !store.Accounts.Contains(account)) return;
        selected = account;
        if (!string.IsNullOrEmpty(Search.Text))
            UpdateAccounts(clearSearch: true);
        else
        {
            syncingSelection = true;
            try { Accounts.SelectedItem = account; }
            finally { syncingSelection = false; }
            AccountSelectionUpdated();
        }
        if (refreshRequests) RefreshSelectedRequests();
    }

    internal void RefreshSelectedRequests()
    {
        if (!RequestsPage.IsVisible || ReferenceEquals(selected, requestsAccount)) return;
        if (busy)
            refreshRequestsAfterOperation = true;
        else
            _ = Run(LoadRequests);
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (initialized && !syncingSelection) UpdateAccounts();
    }

    private void SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection || !ReferenceEquals(e.Source, Accounts) || Accounts.SelectedItem is not StoredAccount account) return;
        selected = account;
        AccountSelectionUpdated();
    }

    private void AccountSelectionUpdated()
    {
        GuardAccount.Text = selected?.Account.AccountName ?? "请选择账号";
        SelectedActions.IsVisible = selected != null;
        RefreshCode();
        if (selected != null && !timeSyncStarted) _ = SyncSteamTime();
        UpdateCodeTimer();
        AccountsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void UpdateCodeTimer()
    {
        if (selected == null || !AccountsPage.IsVisible || !this.IsAttachedToVisualTree() ||
            TopLevel.GetTopLevel(this) is Window window && (!window.IsVisible || window.WindowState == WindowState.Minimized))
        {
            codeTimer.Stop();
            return;
        }

        if (codeTimer.IsEnabled) return;
        RefreshCode();
        codeTimer.Start();
    }

    private void RefreshCode()
    {
        var milliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + offset * 1000;
        var now = milliseconds / 1000;
        var account = selected?.Account;
        var period = now / 30;
        if (!ReferenceEquals(account, displayedCodeAccount) || period != displayedCodePeriod)
        {
            Code.Text = account?.GenerateSteamGuardCodeForTime(now) ?? "—";
            displayedCodeAccount = account;
            displayedCodePeriod = period;
        }
        CodeLifetime.Value = selected == null ? 0 : 30 - now % 30;
        Countdown.Text = selected == null ? "每 30 秒更新" : $"{CodeLifetime.Value:0} 秒后刷新";
        Copy.IsEnabled = selected != null;
        // Pair countdown updates on even seconds so the timer still reaches the exact code rollover.
        codeTimer.Interval = TimeSpan.FromMilliseconds(2000 - milliseconds % 2000);
    }

    private async void CopyClick(object? sender, RoutedEventArgs e) => await CopyCode();

    internal Task CopyCode() => Run(async () =>
    {
        RefreshCode();
        if (selected != null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(Code.Text);
            SetStatus("验证码已复制。");
        }
    });

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
        if (closeOverlay != null)
        {
            if (e.Key == Key.Escape)
            {
                closeOverlay();
                e.Handled = true;
            }
            return;
        }
        if (busy)
        {
            if (e.Key == Key.Escape && steamLoginCancellation is { } cancellation)
            {
                cancellation.Cancel();
                e.Handled = true;
            }
            return;
        }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
        if (e.Key == Key.F && AccountsPage.IsVisible)
        {
            Search.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.C && e.Source is not TextBox && selected != null)
        {
            _ = CopyCode();
            e.Handled = true;
        }
    }

    private void AccountKeyDown(object? sender, KeyEventArgs e)
    {
        if (selected != null && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Up or Key.Down)
        {
            var current = selected;
            var delta = e.Key == Key.Up ? -1 : 1;
            _ = Run(() =>
            {
                store.Move(current, delta);
                UpdateAccounts(current.Account);
                return Task.CompletedTask;
            });
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.KeySymbol is { Length: 1 } symbol && char.IsLetterOrDigit(symbol[0]))
        {
            Search.Focus();
            Search.Text = symbol;
            Search.CaretIndex = symbol.Length;
            e.Handled = true;
        }
    }

    private void SetStatus(string? message, bool persistent = false)
    {
        statusTimer.Stop();
        Status.Text = message;
        StatusBar.IsVisible = !string.IsNullOrEmpty(message);
        if (StatusBar.IsVisible && !persistent) statusTimer.Start();
    }

    private void CancelSteamLoginClick(object? sender, RoutedEventArgs e) => steamLoginCancellation?.Cancel();

    private void UpdateBackgroundInput()
    {
        var blocked = busy || closeOverlay != null;
        var canCancelLogin = steamLoginCancellation != null && closeOverlay == null;
        Shell.IsHitTestVisible = !blocked || canCancelLogin;
        PageScroll.IsHitTestVisible = !blocked;
        Sidebar.IsHitTestVisible = !blocked;
        AddAccount.IsHitTestVisible = !blocked;
        CancelSteamLogin.IsVisible = canCancelLogin;
        if (blocked)
            KeyboardNavigation.SetTabNavigation(Shell, KeyboardNavigationMode.None);
        else
            Shell.ClearValue(KeyboardNavigation.TabNavigationProperty);
    }

    private void BlockBackgroundKeyInput(object? sender, RoutedEventArgs e)
    {
        if ((busy || closeOverlay != null) && !ReferenceEquals(e.Source, CancelSteamLogin))
            e.Handled = true;
    }

    private async Task Run(Func<Task> operation,
        [System.Runtime.CompilerServices.CallerMemberName] string operationName = "")
    {
        if (busy || closeOverlay != null) return;
        busy = true;
        UpdateBackgroundInput();
        try
        {
            if (AppLog.Enabled)
                foreach (var item in store.Accounts) AppLog.ProtectAccount(item.Account);
            AppLog.Info("Operation", operationName + " started.");
            await operation();
            AppLog.Info("Operation", operationName + " completed.");
            if (store.TakeCleanupWarning() is { } warning) SetStatus(warning);
        }
        catch (OperationCanceledException) { AppLog.Info("Operation", "Operation cancelled."); }
        catch (SteamGuardAccount.WGTokenInvalidException ex)
        {
            AppLog.Error("Session", ex);
            SetStatus("Steam 会话已失效。请在账号操作中重新登录。");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            AppLog.Error("Operation", ex);
            SetStatus("无法读取账号数据。请检查 maFile、manifest.json 或加密口令。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
        {
            AppLog.Error("Operation", ex);
            SetStatus(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Operation", ex);
            SetStatus("无法读写账号文件。请检查账号目录和访问权限。");
        }
        catch (Exception ex)
        {
            AppLog.Error("Operation", ex);
            SetStatus("操作失败。请检查网络和 Steam 会话后重试。");
        }
        finally
        {
            busy = false;
            UpdateBackgroundInput();
            if (refreshRequestsAfterOperation)
            {
                refreshRequestsAfterOperation = false;
                RefreshSelectedRequests();
            }
        }
    }
}
