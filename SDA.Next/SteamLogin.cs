using SteamAuth;
using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.Internal;
using Avalonia.Threading;

namespace SdaNext;

public partial class AuthenticatorView
{
    private CancellationTokenSource? steamLoginCancellation;

    private async Task<(string Username, SessionData Session)?> SignInWithCredentials(SteamGuardAccount? account)
    {
        var values = await InputFields("登录 Steam", account == null
                ? "使用 Steam 账号登录以绑定验证器。"
                : "验证 Steam 账号并更新本地会话。",
            [("Steam 账号", account?.AccountName ?? "", false, account != null), ("密码", "", true, false)],
            input => string.IsNullOrWhiteSpace(input[0]) || input[1].Length == 0 ? "请输入 Steam 账号和密码。" : null,
            "登录");
        if (values == null) return null;

        var username = values[0].Trim();
        var password = values[1];
        values[1] = "";
        AppLog.Protect(username, password);
        if (account != null) AppLog.ProtectAccount(account);
        AppLog.Info("Login", account == null ? "Starting Steam login." : "Starting Steam session renewal.");
        using var cancellation = new CancellationTokenSource();
        // Android networks frequently block or delay Steam's raw TCP CM endpoints.
        // Leave enough time for the WebSocket attempt and the TCP fallback to run.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(OperatingSystem.IsAndroid() ? 50 : 25));
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token, timeout.Token);
        var token = attempt.Token;
        var connected = false;
        steamLoginCancellation = cancellation;
        UpdateBackgroundInput();
        SetStatus("正在连接 Steam…", persistent: true);
        try
        {
            var login = Task.Run(() => AuthenticateSteam(username, password, account, async () =>
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    token.ThrowIfCancellationRequested();
                    timeout.CancelAfter(TimeSpan.FromMinutes(5));
                    connected = true;
                    SetStatus("正在登录 Steam…", persistent: true);
                });
            }, token), token);
            var session = await login.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (account?.Session?.SteamID is > 0 && account.Session.SteamID != session.SteamID)
                throw new InvalidOperationException("登录的 Steam 账号与本地认证器不匹配。");
            SetStatus(null);
            return (username, session);
        }
        catch (SteamKit2.Authentication.AuthenticationException ex)
        {
            AppLog.Error("Login authentication", ex);
            throw new InvalidOperationException("Steam 拒绝了登录，请核对账号、密码和验证码。");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            AppLog.Info("Login", connected ? "Authentication timed out." : "Connection timed out.");
            throw new InvalidOperationException(connected ? "Steam 登录已超时。" : "连接 Steam 超时，请检查网络后重试。");
        }
        catch (OperationCanceledException)
        {
            SetStatus("已取消 Steam 登录。");
            return null;
        }
        finally
        {
            if (token.IsCancellationRequested) closeOverlay?.Invoke();
            steamLoginCancellation = null;
            UpdateBackgroundInput();
        }
    }

    private async Task<SessionData> AuthenticateSteam(string username, string password, SteamGuardAccount? account,
        Func<Task> reportConnected, CancellationToken cancellationToken)
    {
        SteamClient? client = null;
        var stage = "connect";
        try
        {
#if ANDROID
            var protocols = new[] { ProtocolTypes.WebSocket, ProtocolTypes.Tcp };
#else
            var protocols = new[] { ProtocolTypes.Tcp, ProtocolTypes.WebSocket };
#endif
            foreach (var protocol in protocols)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attemptClient = new SteamClient(SteamConfiguration.Create(builder =>
                {
                    builder.WithConnectionTimeout(TimeSpan.FromSeconds(20));
                    builder.WithProtocolTypes(protocol);
#if ANDROID
                    // SteamKit passes this client to ClientWebSocket.ConnectAsync.
                    // Use the managed handler explicitly for directory requests and WebSocket upgrades.
                    builder.WithHttpClientFactory(_ => new HttpClient(new SocketsHttpHandler
                    {
                        ConnectTimeout = TimeSpan.FromSeconds(20)
                    }));
#endif
                }));
                var connected = false;
                try
                {
                    AppLog.Info("Login", $"Connecting with Steam {protocol}.");
                    connected = await ConnectSteam(attemptClient, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    attemptClient.Disconnect();
                    throw;
                }
                catch (Exception ex)
                {
                    AppLog.Error("Login " + protocol, ex);
                }

                if (connected)
                {
                    client = attemptClient;
                    break;
                }

                attemptClient.Disconnect();
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }

            if (client == null)
                throw new InvalidOperationException("无法连接 Steam，请检查网络后重试。");

            await reportConnected();
            stage = "begin authentication session";
            AppLog.Info("Login", "Connection established. Beginning authentication session.");
            var prompt = new SteamAuthenticator(account,
                (title, message) => Input(title, message, "验证码"), cancellationToken);
            var authentication = await client.Authentication.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
            {
                Username = username,
                Password = password,
                IsPersistentSession = false,
                PlatformType = EAuthTokenPlatformType.k_EAuthTokenPlatformType_MobileApp,
                ClientOSType = EOSType.Android9,
                Authenticator = prompt
            }).WaitAsync(cancellationToken);
            password = "";
            stage = "poll authentication session";
            AppLog.Info("Login", "Waiting for authentication result.");
            var result = await authentication.PollingWaitForResultAsync(cancellationToken);
            AppLog.Protect(result.AccessToken, result.RefreshToken);
            AppLog.Info("Login", "Authentication completed.");
            return new SessionData
            {
                SteamID = authentication.SteamID.ConvertToUInt64(),
                AccessToken = result.AccessToken,
                RefreshToken = result.RefreshToken
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException and
                                   not SteamKit2.Authentication.AuthenticationException && !cancellationToken.IsCancellationRequested)
        {
            AppLog.Error("Login " + stage, ex);
            throw new InvalidOperationException(stage == "connect"
                ? "无法连接 Steam，请检查网络后重试。"
                : "Steam 登录失败，请核对账号、密码和验证码。");
        }
        finally
        {
            client?.Disconnect();
        }
    }

    private static async Task<bool> ConnectSteam(SteamClient client, CancellationToken cancellationToken)
    {
        using var logging = AppLog.BeginSteamConnectionLogging();
#if ANDROID
        // Await discovery here so its exception reaches our connection error log.
        // CMClient.Connect otherwise converts discovery failures into DisconnectedCallback.
        AppLog.Info("Login", "Resolving Steam servers with SocketsHttpHandler.");
        var server = await client.Configuration.ServerList
            .GetNextServerCandidateAsync(client.Configuration.ProtocolTypes).WaitAsync(cancellationToken);
        if (server == null)
            throw new InvalidOperationException("Steam 未返回可用的连接服务器。");
        cancellationToken.ThrowIfCancellationRequested();
        client.Connect(server);
#else
        client.Connect();
#endif
        while (true)
        {
            var callback = await client.WaitForCallbackAsync(cancellationToken);
            if (callback is SteamClient.ConnectedCallback)
                return true;
            if (callback is SteamClient.DisconnectedCallback disconnected && !disconnected.UserInitiated)
            {
                AppLog.Info("Login", "Steam disconnected before the connection completed.");
                return false;
            }
        }
    }

    private async Task<SessionData?> SignIn(SteamGuardAccount account) =>
        (await SignInWithCredentials(account))?.Session;

    private async Task LinkAccount()
    {
        var signedIn = await SignInWithCredentials(null);
        if (signedIn == null) return;
        var (username, session) = signedIn.Value;
        if (store.Accounts.Any(item => item.Account.Session?.SteamID == session.SteamID ||
            string.Equals(item.Account.AccountName, username, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("此账号已在账号库中，请使用「重新登录」。");

        if (!await Confirm("绑定 Steam Guard", $"为 {username} 绑定 Steam Guard 验证器？", "继续绑定")) return;
        var initialPasskey = await FirstAccountPasskey();
        var linker = new AuthenticatorLinker(session);
        var result = await linker.AddAuthenticator();
        if (result == AuthenticatorLinker.LinkResult.MustProvidePhoneNumber)
        {
            if (!await LinkPhone(linker)) return;
            result = await linker.AddAuthenticator();
        }
        if (result == AuthenticatorLinker.LinkResult.AuthenticatorPresent)
            throw new InvalidOperationException("此账号已绑定验证器。请导入现有 maFile，或在 Steam 上移除现有验证器后再次绑定。");
        if (result != AuthenticatorLinker.LinkResult.AwaitingFinalization)
            throw new InvalidOperationException("Steam 未能开始绑定验证器。请检查账号及手机验证状态。");

        var account = linker.LinkedAccount;
        if (string.IsNullOrWhiteSpace(account.AccountName)) account.AccountName = username;
        StoreNewAccount(account, initialPasskey);
        UpdateAccounts(account);
        try
        {
            var wrongCode = false;
            while (true)
            {
                var values = await InputFields("完成验证器绑定",
                    $"请抄下撤销码 {account.RevocationCode}，然后输入撤销码和 Steam 发到手机上的短信验证码。" +
                    (wrongCode ? " 上次输入的短信验证码无效。" : ""),
                    [("短信验证码", "", false, false), ("撤销码", "", false, false)],
                    input => string.Equals(input[1].Trim(), account.RevocationCode, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(input[0]) ? null : "请输入短信验证码及显示的撤销码。", "完成绑定");
                if (values == null) break;

                var finalization = await linker.FinalizeAddAuthenticator(values[0].Trim());
                if (finalization == AuthenticatorLinker.FinalizeResult.BadSMSCode)
                {
                    wrongCode = true;
                    continue;
                }
                if (finalization != AuthenticatorLinker.FinalizeResult.Success)
                    throw new InvalidOperationException("Steam 未确认绑定完成。已保留账号文件和撤销码，请检查 Steam Guard 状态。");

                store.SaveAccount(account);
                UpdateAccounts(account);
                SetStatus("Steam Guard 已绑定。");
                await Notice("绑定成功", $"请妥善保管撤销码 {account.RevocationCode}。");
                return;
            }

            if (await Confirm("取消绑定", "Steam 尚未收到最终确认。是否删除刚才保存的临时账号文件？", "删除临时文件"))
            {
                store.Remove(store.Find(account)!, true);
                UpdateAccounts();
            }
        }
        finally
        {
        }
    }

    private void StoreNewAccount(SteamGuardAccount account, string? password)
    {
        if (store.Accounts.Count == 0 && password != null)
            store.SaveFirstAccount(account, password);
        else
            store.SaveAccount(account);
    }

    private async Task<bool> LinkPhone(AuthenticatorLinker linker)
    {
        while (true)
        {
            switch (await linker.AddPhoneNumber())
            {
                case AuthenticatorLinker.PhoneLinkResult.PhoneAdded:
                    return true;
                case AuthenticatorLinker.PhoneLinkResult.MustProvidePhoneNumber:
                    var information = await InputFields("绑定手机", "Steam 要求账号绑定可接收短信的手机号码。",
                        [("号码（含国际区号）", "", false, false), ("国家或地区代码（可选）", "", false, false)],
                        values =>
                        {
                            var number = NormalizePhone(values[0]);
                            if (!number.StartsWith('+') || number.Length < 5 || !number[1..].All(char.IsAsciiDigit))
                                return "请输入以 + 开头的完整号码。";
                            var region = values[1].Trim();
                            return region.Length != 0 && (region.Length != 2 || !region.All(char.IsAsciiLetter))
                                ? "国家或地区代码须为两个字母，例如 CN。" : null;
                        });
                    if (information == null) return false;
                    linker.PhoneNumber = NormalizePhone(information[0]);
                    linker.PhoneCountryCode = information[1].Trim().ToUpperInvariant();
                    break;
                case AuthenticatorLinker.PhoneLinkResult.MustConfirmEmail:
                    if (!await Confirm("确认电子邮件", $"打开 Steam 发往 {linker.ConfirmationEmailAddress} 的邮件，点击其中的确认链接后继续。", "已确认邮件"))
                        return false;
                    break;
                case AuthenticatorLinker.PhoneLinkResult.MustConfirmSMS:
                    var code = await Input("验证手机号码", "输入 Steam 发来的手机验证短信验证码。", "短信验证码");
                    if (code == null) return false;
                    linker.PhoneSMSCode = code.Trim();
                    break;
                default:
                    if (!await Confirm("无法绑定手机", "Steam 未能添加此号码。是否使用其他号码重试？", "重新输入"))
                        return false;
                    linker.PhoneNumber = null;
                    break;
            }
        }
    }

    private static string NormalizePhone(string value) =>
        string.Concat(value.Where(character => character is not (' ' or '-' or '(' or ')')));

    private sealed class SteamAuthenticator(SteamGuardAccount? account,
        Func<string, string, Task<string?>> requestCode, CancellationToken cancellationToken) : IAuthenticator
    {
        private int generated;

        public Task<bool> AcceptDeviceConfirmationAsync() => Task.FromResult(false);

        public async Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect)
        {
            if (account != null && generated < 2)
            {
                if (previousCodeWasIncorrect)
                {
                    var time = await TimeAligner.GetSteamTimeAsync().WaitAsync(cancellationToken);
                    await Task.Delay(TimeSpan.FromSeconds(30 - time % 30), cancellationToken);
                }
                generated++;
                var code = await account.GenerateSteamGuardCodeAsync().WaitAsync(cancellationToken);
                AppLog.Protect(code);
                return code;
            }
            return await Prompt("Steam Guard 验证码", previousCodeWasIncorrect
                ? "上次验证码无效。请输入当前验证器显示的验证码。"
                : "输入当前验证器显示的 Steam Guard 验证码。");
        }

        public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) =>
            Prompt("电子邮件验证码", previousCodeWasIncorrect
                ? $"上次验证码无效。请重新输入 Steam 发往 {email} 的验证码。"
                : $"输入 Steam 发往 {email} 的验证码。");

        private async Task<string> Prompt(string title, string description)
        {
            var value = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return requestCode(title, description);
            });
            var code = value?.Trim() ?? throw new OperationCanceledException();
            AppLog.Protect(code);
            return code;
        }
    }
}
