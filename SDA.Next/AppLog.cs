using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using SteamKit2;
using SteamAuth;

namespace SdaNext;

internal static class AppLog
{
    private static readonly object gate = new();
    private static readonly Regex sensitiveFields = new(
        """(?i)(["']?(?:password|passwd|access_?token|refresh_?token|steamLoginSecure|shared_?secret|identity_?secret|revocation_?code|session_?id|guard_?code|auth_?code|account_?name|username|steam_?id|secret_?1)["']?\s*[:=]\s*)(?:"[^"]*"|'[^']*'|[^\s,;&}]+)""",
        RegexOptions.CultureInvariant);
    private static readonly Regex queryValues = new("([?&][^=\\s&#]+)=([^\\s&#]*)", RegexOptions.CultureInvariant);
    private static readonly Regex jwt = new(@"\beyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\b",
        RegexOptions.CultureInvariant);
    private static readonly HashSet<string> sensitiveValues = new(StringComparer.Ordinal);
    private static StreamWriter? writer;
    private static int connectionScopes;
    private static string? lastError;

    static AppLog()
    {
        DebugLog.Enabled = false;
        DebugLog.AddListener(LogSteamConnection);
    }

    internal static bool Enabled { get { lock (gate) return writer != null; } }
    internal static string? LastError { get { lock (gate) return lastError; } }

    internal static void SetEnabled(bool enabled)
    {
        lock (gate)
        {
            if (enabled == (writer != null)) return;
            if (!enabled)
            {
                CloseWriter();
                return;
            }

            var file = LogStorage.Create(NewName("log"));
            StreamWriter? next = null;
            try
            {
                next = new StreamWriter(file.Stream, new UTF8Encoding(false)) { AutoFlush = true };
                next.WriteLine($"{DateTimeOffset.Now:O} [INFO] App | Logging enabled. " +
                    $"Version={typeof(AppLog).Assembly.GetName().Version}, " +
                    $"OS={RuntimeInformation.OSDescription}, Runtime={RuntimeInformation.FrameworkDescription}, " +
                    $"Architecture={RuntimeInformation.ProcessArchitecture}");
                writer = next;
                lastError = null;
                DebugLog.Enabled = connectionScopes > 0;
            }
            catch
            {
                try { if (next != null) next.Dispose(); else file.Stream.Dispose(); }
                catch { }
                try { LogStorage.Delete(file.Location); }
                catch { }
                throw;
            }
        }
    }

    internal static void Initialize(bool enabled)
    {
        if (!enabled) return;
        try { SetEnabled(true); }
        catch (Exception ex)
        {
            lock (gate) lastError = ex.GetType().Name + ": " + Redact(ex.Message);
        }
    }

    internal static void Protect(params string?[] values)
    {
        lock (gate)
        {
            if (writer == null) return;
            foreach (var value in values)
                if (value is { Length: >= 4 }) sensitiveValues.Add(value);
        }
    }

    internal static void Info(string category, string message) => Write("INFO", category, message);

    internal static void ProtectAccount(SteamGuardAccount account) => Protect(account.AccountName,
        account.SharedSecret, account.IdentitySecret, account.Secret1, account.RevocationCode,
        account.Session?.AccessToken, account.Session?.RefreshToken, account.Session?.SessionID,
        account.Session?.SteamID.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal static void Error(string category, Exception exception)
    {
        lock (gate)
        {
            if (writer == null) return;
            var details = new StringBuilder();
            AppendException(details, exception);
            Write("ERROR", category, details.ToString());
        }
    }

    private static void AppendException(StringBuilder details, Exception exception)
    {
        details.Append(exception.GetType().FullName).Append(" (0x").Append(exception.HResult.ToString("X8"))
            .AppendLine(")");
        // Parser and cryptography exceptions can quote account file contents.
        if (exception is not JsonException and not CryptographicException and not FormatException)
            details.AppendLine(exception.Message);
        details.AppendLine(exception.StackTrace);
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions) AppendException(details, inner);
        }
        else if (exception.InnerException is { } inner)
            AppendException(details, inner);
    }

    private static string Redact(string text)
    {
        foreach (var value in sensitiveValues.OrderByDescending(value => value.Length))
            text = text.Replace(value, "[REDACTED]", StringComparison.Ordinal);
        text = sensitiveFields.Replace(text, "$1[REDACTED]");
        text = queryValues.Replace(text, "$1=[REDACTED]");
        return jwt.Replace(text, "[REDACTED]");
    }

    private static void Write(string level, string category, string message)
    {
        lock (gate)
        {
            if (writer == null) return;
            try
            {
                var entry = $"{DateTimeOffset.Now:O} [{level}] {category} | {Redact(message)}";
                writer.WriteLine(entry);
#if ANDROID
                global::Android.Util.Log.WriteLine(level == "ERROR"
                    ? global::Android.Util.LogPriority.Warn : global::Android.Util.LogPriority.Info,
                    "SDA.Next." + category, entry);
#endif
            }
            catch (Exception ex)
            {
                lastError = ex.GetType().Name + ": " + Redact(ex.Message);
                CloseWriter();
            }
        }
    }

    internal static string Export()
    {
        lock (gate)
        {
            writer?.Flush();
            var logs = LogStorage.EnumerateLogs();
            if (logs.Length == 0)
                throw new InvalidOperationException("尚无日志。请先开启日志记录，再复现问题后导出。");

            var name = NewName("zip");
            var file = LogStorage.Create(name);
            try
            {
                using (file.Stream)
                using (var archive = new ZipArchive(file.Stream, ZipArchiveMode.Create))
                {
                    foreach (var log in logs)
                    {
                        using var source = LogStorage.OpenRead(log.Location);
                        using var destination = archive.CreateEntry(log.Name, CompressionLevel.Fastest).Open();
                        source.CopyTo(destination);
                    }
                }
                return Path.Combine(LogStorage.DirectoryDisplayName, name);
            }
            catch
            {
                try { LogStorage.Delete(file.Location); }
                catch { }
                throw;
            }
        }
    }

    private static string NewName(string extension) =>
        $"SDA.Next-{DateTimeOffset.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..8]}.{extension}";

    internal static IDisposable BeginSteamConnectionLogging()
    {
        lock (gate)
        {
            connectionScopes++;
            DebugLog.Enabled = writer != null;
            return new ConnectionLoggingScope();
        }
    }

    private sealed class ConnectionLoggingScope : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                connectionScopes--;
                DebugLog.Enabled = writer != null && connectionScopes > 0;
            }
        }
    }

    private static void LogSteamConnection(string category, string message)
    {
        lock (gate)
        {
            if (writer == null || connectionScopes == 0) return;
            if (category == "ServerList" || category.EndsWith("/CMClient", StringComparison.Ordinal) ||
                category.EndsWith("/WebSocketContext", StringComparison.Ordinal) ||
                category.EndsWith("/TcpConnection", StringComparison.Ordinal))
                Write("DEBUG", "Login", category + " | " + message);
        }
    }

    private static void CloseWriter()
    {
        var previous = writer;
        writer = null;
        DebugLog.Enabled = false;
        sensitiveValues.Clear();
        try { previous?.Dispose(); }
        catch { }
    }
}
