using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SteamAuth;
using StoredAccount = SdaNext.AccountStore.StoredAccount;

namespace SdaNext;

public partial class AuthenticatorView
{
    private StoredAccount? requestsAccount;
    private readonly List<(CheckBox Box, Confirmation Item)> tradeSelections = [];
    private static readonly string[] imageDomains = ["steamstatic.com", "steamcommunity.com", "steamusercontent.com", "akamaihd.net"];
    private static readonly HttpClient imageClient = new(new HttpClientHandler { MaxConnectionsPerServer = 4 })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 2_000_000
    };

    private async void RefreshRequestsClick(object? sender, RoutedEventArgs e) => await Run(LoadRequests);

    private void ClearRequests()
    {
        Requests.Children.Clear();
        tradeSelections.Clear();
        requestsAccount = null;
    }

    private void ResetRequestsPage()
    {
        ClearRequests();
        requestsAccount = selected;
        var tradePage = page == "Trades";
        var hasAccount = requestsAccount != null;
        RefreshRequests.IsEnabled = hasAccount;
        ScanQr.IsVisible = !tradePage;
        ScanQr.IsEnabled = hasAccount;
        SelectAll.IsVisible = ApproveTrades.IsVisible = RejectTrades.IsVisible = tradePage;
        UpdateTradeButtons();
        RequestsMessage.Text = hasAccount ? "点击「刷新列表」获取 Steam 请求。" :
            store.IsLocked && store.IsEncrypted ? "请先从账号页面解锁账号库。" : "请先添加 Steam 账号。";
    }

    private async Task LoadRequests()
    {
        ResetRequestsPage();
        if (selected is not { } current) return;
        RequestsMessage.Text = "正在从 Steam 获取请求…";
        try
        {
            var account = await EnsureSession(current.Account, interactive: true);
            requestsAccount = selected;
            if (account == null)
            {
                RequestsMessage.Text = "Steam 会话需要重新登录。";
                return;
            }

            if (page == "Trades")
            {
                ShowTrades(await account.FetchConfirmationsAsync() ?? []);
            }
            else
            {
                var items = await account.FetchLoginSessionsAsync();
                foreach (var session in items) Requests.Children.Add(LoginRow(account, session));
                RequestsMessage.Text = items.Length == 0 ? "没有待处理的登录请求。" : $"待确认 {items.Length} 条";
            }
        }
        catch
        {
            RequestsMessage.Text = "获取请求失败。";
            throw;
        }
    }

    private void ShowTrades(IEnumerable<Confirmation> items)
    {
        foreach (var item in items) Requests.Children.Add(TradeRow(item));
        RequestsMessage.Text = tradeSelections.Count == 0 ? "没有待处理的交易或市场请求。" : $"待确认 {tradeSelections.Count} 条";
        UpdateTradeButtons();
    }

    private Border TradeRow(Confirmation item)
    {
        var selection = new CheckBox { VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(selection, $"选中 {item.Headline}");
        selection.IsCheckedChanged += (_, _) => UpdateTradeButtons();
        tradeSelections.Add((selection, item));
        var details = new StackPanel { Spacing = 5 };
        details.Children.Add(new TextBlock { Text = item.Headline, Classes = { "cardTitle" }, TextWrapping = TextWrapping.Wrap });
        if (item.Creator != 0) details.Children.Add(Paragraph(item.Creator.ToString()));
        if (item.Summary is { Count: > 0 }) details.Children.Add(Paragraph(string.Join("\n", item.Summary)));
        var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,*"), ColumnSpacing = 8 };
        row.Children.Add(selection);
        if (TrySteamImage(item.Icon) is { } image)
        {
            Grid.SetColumn(image, 1);
            row.Children.Add(image);
        }
        Grid.SetColumn(details, 2);
        row.Children.Add(details);
        return new Border { Classes = { "card" }, Child = row };
    }

    private static Image? TrySteamImage(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!imageDomains.Any(domain => uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))) return null;
        var image = new Image { Width = 50, Height = 50, IsVisible = false, VerticalAlignment = VerticalAlignment.Top };
        CancellationTokenSource? download = null;
        image.AttachedToVisualTree += async (_, _) =>
        {
            using var request = new CancellationTokenSource();
            download = request;
            try
            {
                using var response = await imageClient.GetAsync(uri, request.Token);
                if (!response.IsSuccessStatusCode || request.IsCancellationRequested) return;
                using var stream = await response.Content.ReadAsStreamAsync(request.Token);
                var bitmap = Bitmap.DecodeToWidth(stream, 100);
                if (!request.IsCancellationRequested)
                {
                    image.Source = bitmap;
                    image.IsVisible = true;
                }
                else bitmap.Dispose();
            }
            catch (Exception)
            {
                // A missing thumbnail still leaves the full confirmation text available.
            }
            finally
            {
                if (download == request) download = null;
            }
        };
        image.DetachedFromVisualTree += (_, _) =>
        {
            download?.Cancel();
            var bitmap = image.Source as IDisposable;
            image.Source = null;
            image.IsVisible = false;
            bitmap?.Dispose();
        };
        return image;
    }

    private Border LoginRow(SteamGuardAccount account, LoginSessionConfirmation session)
    {
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (bool approve in new[] { true, false })
        {
            var button = ChoiceButton(approve ? "批准登录" : "拒绝登录", approve);
            button.Click += async (_, _) => await Run(async () =>
            {
                await DecideLogin(account, session, approve);
                await LoadRequests();
            });
            buttons.Children.Add(button);
        }
        return new Border
        {
            Classes = { "card" },
            Child = new StackPanel
            {
                Spacing = 9,
                Children =
                {
                    new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(session.DeviceFriendlyName) ? "Steam 登录请求" : session.DeviceFriendlyName,
                        Classes = { "cardTitle" }, TextWrapping = TextWrapping.Wrap
                    },
                    Paragraph(DescribeLogin(session)),
                    buttons
                }
            }
        };
    }

    private static string DescribeLogin(LoginSessionConfirmation session)
    {
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(session.Location)) details.Add(session.Location);
        if (!string.IsNullOrWhiteSpace(session.IP)) details.Add("IP " + session.IP);
        if (session.LocationMismatch) details.Add("Steam 标记此位置与常用位置不匹配。");
        if (session.HighUsageLogin) details.Add("Steam 标记此请求为高频登录。");
        return details.Count == 0 ? $"请求编号 {session.ClientID}" : string.Join(" · ", details);
    }

    private async Task DecideLogin(SteamGuardAccount account, LoginSessionConfirmation session, bool approve)
    {
        if (!await account.SetLoginSessionApprovalAsync(session, approve))
            throw new InvalidOperationException("Steam 未接受该决定，请刷新登录请求。");
        SetStatus(approve ? "登录已批准。" : "登录已拒绝。");
    }

    private void SelectAllClick(object? sender, RoutedEventArgs e)
    {
        var select = tradeSelections.Any(item => item.Box.IsChecked != true);
        foreach (var (box, _) in tradeSelections) box.IsChecked = select;
    }

    private void UpdateTradeButtons()
    {
        var count = tradeSelections.Count(item => item.Box.IsChecked == true);
        SelectAll.IsEnabled = tradeSelections.Count > 0;
        SelectAll.Content = count > 0 && count == tradeSelections.Count ? "取消全选" : "全选";
        ApproveTrades.IsEnabled = RejectTrades.IsEnabled = count > 0;
        ApproveTrades.Content = count == 0 ? "确认所选" : $"确认所选（{count}）";
        RejectTrades.Content = count == 0 ? "拒绝所选" : $"拒绝所选（{count}）";
    }

    private async void ApproveTradesClick(object? sender, RoutedEventArgs e) => await Run(() => SubmitTrades(true));
    private async void RejectTradesClick(object? sender, RoutedEventArgs e) => await Run(() => SubmitTrades(false));

    private async Task SubmitTrades(bool approve)
    {
        if (selected == null) return;
        var items = tradeSelections.Where(item => item.Box.IsChecked == true).Select(item => item.Item).ToArray();
        if (items.Length == 0) return;
        var account = await EnsureSession(selected.Account, interactive: true);
        if (account == null) return;
        await DecideTrades(account, items, approve);
        await LoadRequests();
    }

    private async Task DecideTrades(SteamGuardAccount account, Confirmation[] items, bool approve)
    {
        bool success = approve ? await account.AcceptMultipleConfirmations(items) : await account.DenyMultipleConfirmations(items);
        if (!success) throw new InvalidOperationException("Steam 未处理所选确认，请刷新列表后重试。");
        SetStatus(approve ? $"已确认 {items.Length} 条请求。" : $"已拒绝 {items.Length} 条请求。");
    }

    private static bool SessionHasAccess(SessionData session)
    {
        try { return !session.IsAccessTokenExpired(); }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or Newtonsoft.Json.JsonException or NullReferenceException)
        {
            return false;
        }
    }

    private static bool SessionCanRefresh(SessionData session)
    {
        try { return !session.IsRefreshTokenExpired(); }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or Newtonsoft.Json.JsonException or NullReferenceException)
        {
            return false;
        }
    }

    private async Task<SteamGuardAccount?> EnsureSession(SteamGuardAccount account, bool interactive, bool force = false)
    {
        var session = account.Session;
        if (session?.SteamID is > 0)
        {
            if (!force && SessionHasAccess(session)) return account;
            if (SessionCanRefresh(session))
            {
                AppLog.ProtectAccount(account);
                AppLog.Info("Session", "Refreshing access token.");
                var renewed = CopyAccount(account);
                await renewed.Session.RefreshAccessToken();
                AppLog.ProtectAccount(renewed);
                store.SaveAccount(renewed);
                UpdateAccounts();
                AppLog.Info("Session", "Access token refreshed and saved.");
                return renewed;
            }
        }

        if (!interactive || !await Confirm("Steam 会话已过期", $"请重新登录 {account.AccountName} 以处理 Steam 请求。", "重新登录"))
            return null;
        return await RenewLogin(account, select: false) ? store.Find(account)?.Account : null;
    }

}
