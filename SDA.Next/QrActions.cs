#if !ANDROID
using Avalonia.Controls;
#endif
using Avalonia.Interactivity;
using SteamAuth;

namespace SdaNext;

public partial class AuthenticatorView
{
    private async void ScanQrClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (selected == null) return;
        var current = selected.Account;
#if ANDROID
        var url = await QrScanner.ScanCameraAsync();
        if (url == null) return;
#else
        if (Root is not Window window)
            throw new InvalidOperationException("当前平台不支持截屏扫描。");
        var url = await QrScanner.ScanScreen(window);
#endif
        url = url.Trim();
        var challenge = LoginSessionConfirmationApi.ParseQrChallenge(url);

        var decision = await Choose("确认扫码登录",
            $"账号：{current.AccountName}\n请求编号：{challenge.ClientID}\n只有在确认这是你发起的登录时才批准。",
            ("批准登录", "approve"), ("拒绝登录", "deny"));
        if (decision == null) return;
        var account = await EnsureSession(current, interactive: true);
        if (account == null) return;
        bool approve = decision == "approve";
        if (!await account.SetQrLoginApprovalAsync(url, approve))
            throw new InvalidOperationException("Steam 未接受扫码决定。请刷新二维码后重试。");
        SetStatus(approve ? "扫码登录已批准。" : "扫码登录已拒绝。");
        await LoadRequests();
    });
}
