using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SteamAuth;

namespace SdaNext;

public partial class AuthenticatorView
{
    private async void ScanQrClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (selected == null) return;
        var current = selected.Account;
        var choices = new List<(string Label, string Id)>();
        var window = Root as Window;
        if (window != null) choices.Add(("扫描屏幕", "screen"));
        choices.Add(("打开二维码图片", "image"));
        choices.Add(("粘贴登录链接", "link"));
        var option = await Choose("扫描 Steam 登录二维码", $"当前账号：{current.AccountName}", choices.ToArray());
        string? url = null;
        switch (option)
        {
            case "screen" when window != null:
                url = await QrScanner.ScanScreen(window);
                break;
            case "image":
                var files = await Root.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择 Steam 登录二维码图片",
                    FileTypeFilter = [FilePickerFileTypes.ImageAll]
                });
                if (files.Count == 0) return;
                using (var file = files[0])
                await using (var image = await file.OpenReadAsync())
                    url = await Task.Run(() => QrScanner.Decode(image));
                break;
            case "link":
                url = await Input("Steam 登录链接", "粘贴从登录二维码读取的 s.team 链接。", "登录链接");
                break;
        }
        if (string.IsNullOrWhiteSpace(url)) return;
        url = url.Trim();
        LoginSessionConfirmationApi.QrChallenge challenge;
        try { challenge = LoginSessionConfirmationApi.ParseQrChallenge(url); }
        catch (ArgumentException)
        {
            throw new InvalidDataException("该图片或链接不是有效的 Steam 登录请求。");
        }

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
