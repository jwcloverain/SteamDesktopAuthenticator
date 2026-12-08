using System.Security.Cryptography;
using System.Text;
using Avalonia.Platform.Storage;
using Newtonsoft.Json;
using SteamAuth;

namespace SdaNext;

internal sealed class AccountStore(string directory)
{
    internal sealed record Settings(
        [property: JsonProperty("periodic_checking")] bool PeriodicChecking = false,
        [property: JsonProperty("periodic_checking_interval")] int Interval = 5,
        [property: JsonProperty("periodic_checking_checkall")] bool CheckAll = false,
        [property: JsonProperty("auto_confirm_market_transactions")] bool AutoMarket = false,
        [property: JsonProperty("auto_confirm_trades")] bool AutoTrades = false,
        [property: JsonProperty("close_to_tray")] bool CloseToTray = true,
        [property: JsonProperty("theme_color")] string? ThemeColor = null,
        [property: JsonProperty("theme_mode")] string ThemeMode = "system");

    internal sealed record Entry(
        [property: JsonProperty("filename")] string Filename,
        [property: JsonProperty("steamid")] ulong SteamId = 0,
        [property: JsonProperty("encryption_salt")] string? Salt = null,
        [property: JsonProperty("encryption_iv")] string? IV = null);

    internal sealed class Manifest
    {
        [JsonProperty("encrypted")] public bool Encrypted { get; init; }
        [JsonProperty("first_run")] public bool FirstRun { get; init; } = true;
        [JsonProperty("entries", Required = Required.Always)] public Entry[] Entries { get; init; } = [];
        [JsonProperty("periodic_checking")] public bool PeriodicChecking { get; init; }
        [JsonProperty("periodic_checking_interval")] public int Interval { get; init; } = 5;
        [JsonProperty("periodic_checking_checkall")] public bool CheckAll { get; init; }
        [JsonProperty("auto_confirm_market_transactions")] public bool AutoMarket { get; init; }
        [JsonProperty("auto_confirm_trades")] public bool AutoTrades { get; init; }
        [JsonProperty("close_to_tray")] public bool CloseToTray { get; init; } = true;
        [JsonProperty("theme_color")] public string? ThemeColor { get; init; }
        [JsonProperty("theme_mode")] public string ThemeMode { get; init; } = "system";

        [JsonIgnore] public Settings Options => new(PeriodicChecking, Math.Clamp(Interval, 1, 3600), CheckAll,
            AutoMarket, AutoTrades, CloseToTray, ThemeColor, ThemeMode);
    }

    internal sealed record StoredAccount(Entry Entry, SteamGuardAccount Account);

    private sealed class AccountFile : SteamGuardAccount
    {
        [JsonProperty("steamid", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public ulong SteamId { get; set; }
    }

    private readonly List<StoredAccount> accounts = [];
    private string? passkey;
    private bool loaded;
    private Manifest manifest = new();

    public IReadOnlyList<StoredAccount> Accounts => accounts;
    public Settings Options => manifest.Options;
    public bool IsEncrypted => manifest.Encrypted;
    public bool IsLocked => !loaded;
    public bool FirstRun => manifest.FirstRun;
    public string DirectoryPath => directory;
    public string? CleanupWarning { get; private set; }

    public static string DefaultDirectory
    {
        get
        {
            var portable = Path.Combine(AppContext.BaseDirectory, "maFiles");
            return !OperatingSystem.IsAndroid() && Directory.Exists(portable)
                ? portable
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SDA.Next", "maFiles");
        }
    }

    public static Settings? ReadStartupSettings()
    {
        try
        {
            using var file = File.OpenText(Path.Combine(DefaultDirectory, "manifest.json"));
            using var json = new JsonTextReader(file);
            return JsonSerializer.CreateDefault().Deserialize<Settings>(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Open()
    {
        string path = Path.Combine(directory, "manifest.json");
        var found = File.Exists(path) ? ParseManifest(File.ReadAllText(path)) : new Manifest
        {
            Entries = Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory)
                    .Where(IsMaFile).Select(file => new Entry(Path.GetFileName(file))).ToArray()
                : []
        };
        var existing = found.Entries.Where(entry => File.Exists(Path.Combine(directory, entry.Filename))).ToArray();
        manifest = CreateManifest(existing, found.Options, found.Encrypted && existing.Length > 0, found.FirstRun);
        if (!manifest.Encrypted) Unlock(null);
    }

    public void Unlock(string? password)
    {
        var decrypted = manifest.Entries.Select(entry => new StoredAccount(entry,
            Decode(File.ReadAllText(Path.Combine(directory, entry.Filename)), entry, manifest.Encrypted, password))).ToArray();
        accounts.Clear();
        accounts.AddRange(decrypted);
        passkey = manifest.Encrypted ? password : null;
        loaded = true;
    }

    public void RecoverManifest()
    {
        var entries = Directory.EnumerateFiles(directory).Where(IsMaFile)
            .Select(file => new Entry(Path.GetFileName(file))).ToArray();
        var recovered = entries.Select(entry => new StoredAccount(entry,
            Decode(File.ReadAllText(Path.Combine(directory, entry.Filename)), entry, false, null))).ToArray();
        var previousManifest = Path.Combine(directory, "manifest.json");
        if (File.Exists(previousManifest))
            File.Copy(previousManifest, previousManifest + "." + Guid.NewGuid().ToString("N") + ".bak");
        WriteManifest(CreateManifest(entries, new Settings(), false, false));
        accounts.Clear();
        accounts.AddRange(recovered);
        passkey = null;
        loaded = true;
    }

    public static bool IsMaFile(string path) => path.EndsWith(".maFile", StringComparison.OrdinalIgnoreCase);

    public static async Task<string> Read(IStorageFile file)
    {
        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    public static SteamGuardAccount Parse(string json)
    {
        var account = JsonConvert.DeserializeObject<AccountFile>(json);
        if (string.IsNullOrWhiteSpace(account?.AccountName) || string.IsNullOrWhiteSpace(account.SharedSecret))
            throw new InvalidDataException("文件缺少账号名称或 Steam Guard 密钥。");
        if (account.GenerateSteamGuardCodeForTime(0) is not { Length: 5 })
            throw new InvalidDataException("账号文件包含无效的 Steam Guard 密钥。");
        return account;
    }

    private static Manifest ParseManifest(string json)
    {
        var index = JsonConvert.DeserializeObject<Manifest>(json) ?? throw new InvalidDataException("配置文件为空。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in index.Entries)
            if (string.IsNullOrWhiteSpace(entry?.Filename) || entry.Filename.IndexOfAny(['/', '\\', ':']) >= 0 ||
                !IsMaFile(entry.Filename) || !names.Add(entry.Filename))
                throw new InvalidDataException("配置文件包含无效或重复的账号文件名。");
        return index;
    }

    public static async Task<Manifest> ReadManifest(IStorageFolder folder)
    {
        using var file = await folder.GetFileAsync("manifest.json");
        if (file != null)
            return ParseManifest(await Read(file));
        var entries = new List<Entry>();
        await foreach (var item in folder.GetItemsAsync())
        {
            using (item)
                if (item is IStorageFile && IsMaFile(item.Name))
                    entries.Add(new Entry(item.Name));
        }
        return new Manifest { Entries = entries.ToArray() };
    }

    public static async Task<SteamGuardAccount[]> ReadAccounts(IStorageFolder folder, Manifest index, string? password)
    {
        var imported = new List<SteamGuardAccount>();
        foreach (var entry in index.Entries)
        {
            using var file = await folder.GetFileAsync(entry.Filename);
            if (file != null)
                imported.Add(Decode(await Read(file), entry, index.Encrypted, password));
        }
        if (imported.Count == 0 && index.Entries.Length > 0)
            throw new FileNotFoundException("配置中的账号文件均不可用。");
        return imported.ToArray();
    }

    public static async Task<SteamGuardAccount> ReadAccount(IStorageFile file, Func<Task<string?>> requestPassword)
    {
        var json = await Read(file);
        var entryFromName = new Entry(file.Name);
        bool isJson = json.TrimStart().StartsWith('{');
        if (OperatingSystem.IsAndroid())
        {
            // A document picker grant gives access to the selected file.
            if (!isJson)
                throw new InvalidDataException("此文件不是可直接读取的 maFile。若文件已加密，请通过「导入旧版配置」选择含 manifest.json 的 maFiles 目录。");
            return Decode(json, entryFromName, false, null);
        }

        using var folder = await file.GetParentAsync();
        if (folder != null)
        {
            using var manifestFile = await folder.GetFileAsync("manifest.json");
            if (manifestFile != null)
            {
                Manifest? index = null;
                try { index = ParseManifest(await Read(manifestFile)); }
                catch (Exception ex) when (isJson && (ex is JsonException or InvalidDataException)) { }
                var entry = index?.Entries.FirstOrDefault(e => string.Equals(e.Filename, entryFromName.Filename, StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                {
                    bool encrypted = !isJson && index!.Encrypted;
                    var password = encrypted ? await requestPassword() ?? throw new OperationCanceledException() : null;
                    return Decode(json, entry, encrypted, password);
                }
            }
        }
        return Decode(json, entryFromName, false, null);
    }

    private static SteamGuardAccount Decode(string contents, Entry entry, bool encrypted, string? password)
    {
        if (encrypted)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(entry.Salt) || string.IsNullOrEmpty(entry.IV))
                throw new CryptographicException();
            using var aes = Aes.Create();
            aes.Key = DeriveKey(password, entry.Salt);
            contents = Encoding.UTF8.GetString(aes.DecryptCbc(Convert.FromBase64String(contents),
                Convert.FromBase64String(entry.IV))).TrimStart('\uFEFF');
        }
        var account = Parse(contents);
        if (account is AccountFile file && GetSteamId(file) == 0)
        {
            var stem = Path.GetFileNameWithoutExtension(entry.Filename);
            file.SteamId = entry.SteamId != 0 ? entry.SteamId :
                stem.Length == 17 && ulong.TryParse(stem, out var fileId) ? fileId : 0;
        }
        return account;
    }

    private static byte[] DeriveKey(string password, string salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), 50000, HashAlgorithmName.SHA1, 32);

    private static ulong GetSteamId(SteamGuardAccount account, ulong fallback = 0) =>
        account.Session?.SteamID is > 0 ? account.Session.SteamID :
        account is AccountFile { SteamId: > 0 } file ? file.SteamId : fallback;

    public StoredAccount? Find(SteamGuardAccount account) => Find(accounts, account);

    private static StoredAccount? Find(List<StoredAccount> candidates, SteamGuardAccount account)
    {
        var id = GetSteamId(account);
        if (id != 0 && candidates.Find(item => GetSteamId(item.Account, item.Entry.SteamId) == id) is { } exact)
            return exact;
        return candidates.Find(item => (id == 0 || GetSteamId(item.Account, item.Entry.SteamId) == 0) &&
            string.Equals(item.Account.AccountName, account.AccountName, StringComparison.OrdinalIgnoreCase));
    }

    public void SaveAccount(SteamGuardAccount account) =>
        SaveAccounts([account], Options, passkey);

    public void SaveFirstAccount(SteamGuardAccount account, string password) =>
        SaveAccounts([account], Options, password);

    public void Import(SteamGuardAccount[] imported, Manifest source, string? sourcePassword) =>
        SaveAccounts(imported, accounts.Count == 0
                ? source.Options with
                {
                    CloseToTray = Options.CloseToTray,
                    ThemeColor = Options.ThemeColor,
                    ThemeMode = Options.ThemeMode
                }
                : Options,
            passkey ?? (accounts.Count == 0 && source.Encrypted ? sourcePassword : null));

    private void SaveAccounts(IEnumerable<SteamGuardAccount> imported, Settings options, string? password)
    {
        EnsureUnlocked();
        var next = accounts.ToList();
        var staged = new List<StoredAccount>();
        foreach (var account in imported)
        {
            var existing = Find(next, account);
            if (existing != null)
                next[next.IndexOf(existing)] = new StoredAccount(existing.Entry, account);
            else
                next.Add(new StoredAccount(new Entry(""), account));
        }

        // Fresh filenames make the manifest replacement the commit point for the account files.
        try
        {
            for (int index = 0; index < next.Count; index++)
            {
                var existing = next[index];
                if (password == passkey && !string.IsNullOrEmpty(existing.Entry.Filename) &&
                    !imported.Any(account => ReferenceEquals(account, existing.Account))) continue;
                var saved = StageAccount(existing, password);
                staged.Add(saved);
                next[index] = saved;
            }
            Commit(next, options, password);
        }
        catch
        {
            foreach (var account in staged) DeleteFile(account.Entry);
            throw;
        }
    }

    public bool VerifyPasskey(string password) =>
        string.Equals(passkey, password, StringComparison.Ordinal);

    public void ChangePasskey(string? password) => SaveAccounts([], Options, password);

    public string GetPath(StoredAccount account) => Path.Combine(directory, account.Entry.Filename);

    public void Remove(StoredAccount account, bool deleteFile)
    {
        EnsureUnlocked();
        var next = accounts.Where(item => item != account).ToList();
        if (deleteFile)
        {
            Commit(next, Options, next.Count == 0 ? null : passkey);
            return;
        }
        WriteManifest(CreateManifest(next.Select(item => item.Entry), Options, next.Count > 0 && IsEncrypted, false));
        accounts.Remove(account);
        if (next.Count == 0) passkey = null;
    }

    public void Move(StoredAccount account, int delta)
    {
        EnsureUnlocked();
        var next = accounts.ToList();
        var from = next.IndexOf(account);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= next.Count) return;
        next.RemoveAt(from);
        next.Insert(to, account);
        Commit(next, Options, passkey);
    }

    public void SaveSettings(Settings options)
    {
        EnsureUnlocked();
        WriteManifest(CreateManifest(manifest.Entries, options, manifest.Encrypted, false));
    }

    public void SaveWindowPreferences(bool closeToTray, string themeMode) =>
        WriteManifest(CreateManifest(manifest.Entries, Options with { CloseToTray = closeToTray, ThemeMode = themeMode },
            manifest.Encrypted, manifest.FirstRun));

    public void SaveThemeColor(string color) =>
        WriteManifest(CreateManifest(manifest.Entries, Options with { ThemeColor = color },
            manifest.Encrypted, manifest.FirstRun));

    private void Commit(List<StoredAccount> next, Settings options, string? password)
    {
        var entries = next.Select(item => item.Entry).ToArray();
        WriteManifest(CreateManifest(entries, options, next.Count > 0 && password != null, false));
        var keep = entries.Select(entry => entry.Filename).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var obsolete = accounts.Where(item => !keep.Contains(item.Entry.Filename)).ToArray();
        accounts.Clear();
        accounts.AddRange(next);
        passkey = next.Count > 0 ? password : null;
        CleanupWarning = null;
        foreach (var account in obsolete) DeleteFile(account.Entry);
    }

    public string? TakeCleanupWarning()
    {
        var warning = CleanupWarning;
        CleanupWarning = null;
        return warning;
    }

    private void DeleteFile(Entry entry)
    {
        try
        {
            File.Delete(Path.Combine(directory, entry.Filename));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CleanupWarning = $"旧账号文件 {entry.Filename} 无法删除，请检查目录权限。";
        }
    }

    private StoredAccount StageAccount(StoredAccount stored, string? password)
    {
        var account = stored.Account;
        var steamId = GetSteamId(account, stored.Entry.SteamId);
        var stem = steamId == 0 ? "account" : steamId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var filename = stem + "-" + Guid.NewGuid().ToString("N") + ".maFile";
        var entry = new Entry(filename, steamId);
        var contents = JsonConvert.SerializeObject(account);
        if (password != null)
        {
            using var aes = Aes.Create();
            entry = entry with { Salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), IV = Convert.ToBase64String(aes.IV) };
            aes.Key = DeriveKey(password, entry.Salt);
            contents = Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(contents), aes.IV));
        }
        WriteFile(filename, contents);
        return new StoredAccount(entry, account);
    }

    private static Manifest CreateManifest(IEnumerable<Entry> entries, Settings options, bool encrypted, bool firstRun) =>
        new()
        {
            Entries = entries.ToArray(), Encrypted = encrypted, FirstRun = firstRun,
            PeriodicChecking = options.PeriodicChecking, Interval = options.Interval, CheckAll = options.CheckAll,
            AutoMarket = options.AutoMarket, AutoTrades = options.AutoTrades, CloseToTray = options.CloseToTray,
            ThemeColor = options.ThemeColor, ThemeMode = options.ThemeMode
        };

    private void WriteManifest(Manifest next)
    {
        WriteFile("manifest.json", JsonConvert.SerializeObject(next, Formatting.Indented));
        manifest = next;
    }

    private void WriteFile(string name, string contents)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(temporary, Encoding.UTF8, options))
                writer.Write(contents);
            File.Move(temporary, Path.Combine(directory, name), overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void EnsureUnlocked()
    {
        if (IsLocked) throw new InvalidOperationException("请先解锁账号库。");
    }
}
