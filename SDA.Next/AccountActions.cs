using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Newtonsoft.Json;
using SteamAuth;

namespace SdaNext;

public partial class AuthenticatorView
{
    private const string Repository = "https://github.com/jwcloverain/SteamDesktopAuthenticator";

    private async void AddClick(object? sender, RoutedEventArgs e) => await Run(AddAccountChoice);

    private async Task AddAccountChoice()
    {
        if (store.IsLocked) return;
        var action = await Choose("添加账号", "登录 Steam 绑定新的验证器，或导入已有账号。",
            ("绑定验证器", "link"), ("导入 maFile", "file"), ("导入旧版配置", "folder"));
        if (action == "file") await ImportFile();
        if (action == "folder") await ImportFolder();
        if (action == "link") await LinkAccount();
    }

    private async void UnlockClick(object? sender, RoutedEventArgs e) => await Run(Unlock);

    private async void UnlockKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await Run(Unlock);
        }
    }

    private Task Unlock()
    {
        var key = Password.Text;
        Password.Text = "";
        try
        {
            store.Unlock(key);
            if (store.FirstRun) store.SaveSettings(store.Options);
            UpdateAccounts();
            LoadSettings();
            SetStatus("账号库已解锁。");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or InvalidDataException)
        {
            SetStatus("无法解锁账号库，请检查口令和账号文件。");
        }
        return Task.CompletedTask;
    }

    private async Task ImportFile()
    {
        SteamGuardAccount account;
        var stage = "打开文件选择器";
        try
        {
            var files = await Root.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 Steam Guard 账号文件",
                FileTypeFilter = OperatingSystem.IsAndroid() ? null
                    : [new FilePickerFileType("Steam Guard") { Patterns = ["*.maFile", "*.json"] }]
            });
            if (files.Count == 0) return;
            stage = "读取 maFile";
            using var file = files[0];
            if (file.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                if (OperatingSystem.IsAndroid())
                    throw new InvalidDataException("请通过「导入旧版配置」选择包含 manifest.json 的 maFiles 目录。");
                using var folder = await file.GetParentAsync()
                    ?? throw new InvalidOperationException("请选择包含账号文件的 maFiles 目录。");
                await ImportFolder(folder);
                return;
            }
            account = await AccountStore.ReadAccount(file,
                () => Input("解密账号文件", "请输入旧版配置中的加密口令。", "旧版口令", secret: true));
            AppLog.ProtectAccount(account);
        }
        catch (Exception ex) when (OperatingSystem.IsAndroid() && ex is not OperationCanceledException)
        {
            LogImportFailure(stage, ex);
            SetStatus(ex switch
            {
                InvalidDataException => ex.Message,
                JsonException or CryptographicException or FormatException => "maFile 格式或密钥无效，请检查导出的文件。",
                _ => $"无法{stage}。请从系统文件选择器重新选择本地文件。"
            });
            return;
        }

        if (store.Find(account) != null && !await Confirm("替换账号", $"账号库已有 {account.AccountName}。是否使用导入的文件替换？", "替换"))
            return;

        if (account.Session == null || account.Session.SteamID == 0 || !SessionHasAccess(account.Session))
        {
            var choice = await Choose("Steam 会话", "登录后可使用交易确认和登录请求，也可以先导入账号以生成验证码。",
                ("登录 Steam", "login"), ("仅导入账号", "import"));
            if (choice == null) return;
            if (choice == "login")
            {
                var session = await SignIn(account);
                if (session == null) return;
                account.Session = session;
            }
        }

        var previousCount = store.Accounts.Count;
        var password = await FirstAccountPasskey();
        try
        {
            StoreNewAccount(account, password);
        }
        catch (Exception ex) when (OperatingSystem.IsAndroid() && ex is not OperationCanceledException)
        {
            LogImportFailure("保存账号", ex);
            SetStatus("无法将账号保存到本地账号库。");
            return;
        }
        UpdateAccounts(account, clearSearch: true);
        SetStatus(store.Accounts.Count > previousCount
            ? $"已新增 {account.AccountName}，共 {store.Accounts.Count} 个账号。"
            : $"已更新 {account.AccountName}，共 {store.Accounts.Count} 个账号。");
    }

    private static void LogImportFailure(string stage, Exception exception)
    {
        AppLog.Error("Import " + stage, exception);
    }

    private async void ImportFolderClick(object? sender, RoutedEventArgs e) => await Run(ImportFolder);

    private async Task ImportFolder()
    {
        if (store.IsLocked) throw new InvalidOperationException("请先解锁账号库。");
        var provider = Root.StorageProvider;
        if (provider.CanPickFolder)
        {
            var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择旧版安装目录或 maFiles 目录" });
            if (folders.Count == 0) return;
            using var root = folders[0];
            using var nested = await root.GetFolderAsync("maFiles");
            await ImportFolder(nested ?? root);
        }
        else
        {
            var manifests = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择旧版 maFiles 目录中的 manifest.json",
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"], MimeTypes = ["application/json"] }]
            });
            if (manifests.Count == 0) return;
            using var manifest = manifests[0];
            using var folder = await manifest.GetParentAsync()
                ?? throw new InvalidOperationException("当前文件选择器无法访问账号文件夹，请逐个导入 maFile。");
            await ImportFolder(folder);
        }
    }

    private async Task ImportFolder(IStorageFolder folder)
    {
        var manifest = await AccountStore.ReadManifest(folder);
        using var file = await folder.GetFileAsync("manifest.json");
        if (manifest.Entries.Length == 0 && file == null)
            throw new InvalidOperationException("此目录中找不到旧版 manifest.json 或 maFile。");
        var password = manifest.Encrypted
            ? await Input("解密旧版配置", "输入旧版账号库的加密口令。", "旧版口令", secret: true)
            : null;
        if (manifest.Encrypted && password == null) return;
        var accounts = await AccountStore.ReadAccounts(folder, manifest, password);
        if (accounts.Any(account => store.Find(account) != null) &&
            !await Confirm("导入旧版配置", "部分账号已在库中。继续将用旧版文件更新这些账号。", "导入并替换")) return;
        var previousCount = store.Accounts.Count;
        store.Import(accounts, manifest, password);
        UpdateAccounts(accounts.FirstOrDefault(), clearSearch: accounts.Length > 0);
        LoadSettings();
        SetStatus($"新增 {store.Accounts.Count - previousCount} 个账号，当前共 {store.Accounts.Count} 个。");
    }

    private async Task<string?> FirstAccountPasskey()
    {
        if (store.Accounts.Count > 0) return null;
        var result = await InputFields("保护账号文件", "为账号库设置加密口令。两个字段留空可继续使用未加密的账号文件。",
            [("加密口令", "", true, false), ("确认口令", "", true, false)],
            values => values[0] == values[1] ? null : "两次输入的口令不一致。");
        if (result == null) throw new OperationCanceledException();
        return result[0].Length == 0 ? null : result[0];
    }

    private async void EncryptionClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        var encrypted = store.IsEncrypted;
        (string, string, bool, bool)[] fields = encrypted
            ? [("当前口令", "", true, false), ("新口令", "", true, false), ("确认新口令", "", true, false)]
            : [("新口令", "", true, false), ("确认新口令", "", true, false)];
        var result = await InputFields("管理加密", encrypted ? "新口令与确认口令留空可移除加密。" : "设置用于解锁账号库的口令。",
            fields, values =>
            {
                if (encrypted && !store.VerifyPasskey(values[0])) return "当前口令不正确。";
                if (values[^2] != values[^1]) return "两次输入的新口令不一致。";
                return !encrypted && values[^1].Length == 0 ? "请输入新口令。" : null;
            }, "保存");
        if (result == null) return;
        var password = result[^1];
        if (password.Length == 0 &&
            !await Confirm("移除加密", "保存后，能够读取账号目录的人也能读取验证器文件。", "移除加密")) return;
        store.ChangePasskey(password.Length == 0 ? null : password);
        UpdateAccounts();
        LoadSettings();
        SetStatus(password.Length == 0 ? "已移除账号文件加密。" : "已保存加密口令。");
    });

    private async void RemoveClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (selected is not { } current) return;
        var description = $"将 {current.Account.AccountName} 从账号列表中移除。";
        if (store.IsEncrypted)
            description += "\n恢复保留的加密 maFile 需要原 manifest.json 和加密口令。";

        var action = await Dialog<string>("移除列表", description, (finish, body, actions) =>
        {
            var deleteFile = new CheckBox { Content = "并删除 maFile", IsChecked = false };
            var remove = DialogButton("移除列表");
            remove.Click += (_, _) => finish(deleteFile.IsChecked == true ? "delete" : "keep");
            var cancel = DialogButton("取消");
            cancel.Click += (_, _) => finish(null);
            body.Children.Add(deleteFile);
            actions.Children.Add(remove);
            actions.Children.Add(cancel);
            return cancel;
        });
        if (action == null) return;

        var delete = action == "delete";
        store.Remove(current, delete);
        UpdateAccounts();
        SetStatus(delete ? "已移除账号并删除本地 maFile 文件。" : "已移除账号，maFile 位于 " + store.GetPath(current));
    });

    private async void ReloginClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (selected is { } current) await RenewLogin(current.Account);
    });

    private async Task<bool> RenewLogin(SteamGuardAccount account, bool select = true)
    {
        var session = await SignIn(account);
        if (session == null) return false;
        var updated = CopyAccount(account);
        updated.Session = session;
        store.SaveAccount(updated);
        UpdateAccounts(select ? updated : null);
        SetStatus("Steam 会话已更新。");
        return true;
    }

    private async void RefreshSessionClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (selected == null) return;
        var account = await EnsureSession(selected.Account, interactive: true, force: true);
        if (account != null) SetStatus("Steam 会话已刷新。");
    });

    private async void DeactivateClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (selected is not { } current) return;
        var action = await Choose("停用验证器", $"选择 {current.Account.AccountName} 的 Steam Guard 设置。",
            ("改用电子邮件验证", "email"), ("关闭 Steam Guard", "off"));
        if (action == null) return;
        var code = await current.Account.GenerateSteamGuardCodeAsync();
        var confirmation = await InputFields("确认停用验证器",
            $"请备份 {current.Account.AccountName} 的 maFile。Steam 确认停用后，应用会删除本地账号和文件。请输入当前显示的验证码 {code}。",
            [("验证码", "", false, false)], values => string.Equals(values[0].Trim(), code, StringComparison.OrdinalIgnoreCase)
                ? null : "验证码不匹配。", "停用验证器");
        if (confirmation == null) return;
        var account = await EnsureSession(current.Account, interactive: true);
        if (account == null) return;
        if (!await account.DeactivateAuthenticator(action == "email" ? 1 : 2))
            throw new InvalidOperationException("Steam 未能停用验证器。");
        store.Remove(store.Find(account)!, true);
        UpdateAccounts();
        SetStatus(action == "email" ? "Steam Guard 已改用电子邮件验证。" : "Steam Guard 已停用。");
    });

    private SettingsView CreateSettingsPanel()
    {
        var settings = new SettingsView();
        settings.WindowSettings.IsVisible = SupportsCloseToTray;
        settings.ShowDirectory.IsVisible = !OperatingSystem.IsAndroid();
        settings.StorePath.Text = store.DirectoryPath;
        settings.AboutVersion.Text = "SDA.Next · " + AppVersion.ToString(3);
        settings.PaletteButton.Click += PaletteClick;
        settings.ShowDirectory.Click += ShowDirectoryClick;
        settings.Encryption.Click += EncryptionClick;
        settings.ImportFolder.Click += ImportFolderClick;
        settings.CheckUpdates.Click += CheckUpdatesClick;
        settings.ProjectPage.Click += ProjectClick;
        settings.ExportLogs.Click += ExportLogsClick;
        settings.SettingsChanged += SaveSettingsChanged;
        return settings;
    }

    private void LoadSettings()
    {
        if (SettingsPanel is not { } settings) return;
        settings.LoadSettings(store.Options, libraryReady);
        UpdatePaletteAvailability();
        settings.Encryption.IsEnabled = !store.IsLocked && store.Accounts.Count > 0;
        settings.Encryption.Content = store.IsEncrypted ? "管理加密口令" : "设置加密口令";
    }

    private async void SaveSettingsChanged(object? sender, EventArgs e) => await Run(async () =>
    {
        if (!libraryReady || SettingsPanel is not { } panel || !ReferenceEquals(sender, panel)) return;
        var previous = store.Options;
        var closeToTray = SupportsCloseToTray ? panel.CloseBehavior.SelectedIndex == 0 : previous.CloseToTray;
        var mode = panel.AppearanceMode.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
        var preferencesOnly = store.IsLocked || OperatingSystem.IsAndroid();
        var settings = previous with
        {
            CloseToTray = closeToTray,
            ThemeMode = mode,
            LoggingEnabled = panel.LogRecording.IsChecked == true
        };
        if (settings == previous && settings.LoggingEnabled == AppLog.Enabled) return;
        try
        {
            if (settings.LoggingEnabled && !AppLog.Enabled)
            {
#if ANDROID
                var activity = MainActivity.Current ?? throw new InvalidOperationException("Android 活动尚未就绪。");
                if (!await activity.EnsureLogStoragePermissionAsync())
                    throw new InvalidOperationException("保存日志需要 Download 目录的写入权限。");
#endif
            }
            AppLog.SetEnabled(settings.LoggingEnabled);
            if (preferencesOnly) store.SaveWindowPreferences(closeToTray, mode, settings.LoggingEnabled);
            else store.SaveSettings(settings);
        }
        catch
        {
            try { AppLog.SetEnabled(previous.LoggingEnabled); }
            catch { }
            LoadSettings();
            throw;
        }
        if (mode != previous.ThemeMode)
            (Application.Current as App)?.ApplyAppearance(mode, settings.ThemeColor);
        LoadSettings();
        SetStatus("设置已保存。");
    });

    private async void ExportLogsClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
#if ANDROID
        var activity = MainActivity.Current ?? throw new InvalidOperationException("Android 活动尚未就绪。");
        if (!await activity.EnsureLogStoragePermissionAsync())
            throw new InvalidOperationException("导出日志需要 Download 目录的写入权限。");
#endif
        var path = await Task.Run(AppLog.Export);
        await Notice("日志已导出", path);
    });

    private async void ShowDirectoryClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (!Directory.Exists(store.DirectoryPath))
            throw new InvalidOperationException("账号目录将在保存账号或设置后创建。");
        if (OperatingSystem.IsAndroid() || !await Root.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(store.DirectoryPath)))
            SetStatus("账号目录位于 " + store.DirectoryPath);
    });

    private async void ProjectClick(object? sender, RoutedEventArgs e) => await Run(() => OpenLink(Repository));

    private async Task OpenLink(string address)
    {
        if (!await Root.Launcher.LaunchUriAsync(new Uri(address)))
            SetStatus(address);
    }

    private async void CheckUpdatesClick(object? sender, RoutedEventArgs e) =>
        await Run(() => OpenLink(Repository + "/releases/latest"));

    private static SteamGuardAccount CopyAccount(SteamGuardAccount account) =>
        AccountStore.Parse(JsonConvert.SerializeObject(account));
}
