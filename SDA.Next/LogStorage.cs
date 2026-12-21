namespace SdaNext;

internal sealed record LogFile(string Name, string Location);

#if !ANDROID
internal static class LogStorage
{
    internal static string DirectoryDisplayName => OperatingSystem.IsWindows()
        ? @"C:\Users\Documents\SDA.Next\Logs"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SDA.Next", "Logs");

    internal static (Stream Stream, string Location) Create(string name)
    {
        Directory.CreateDirectory(DirectoryDisplayName);
        var path = Path.Combine(DirectoryDisplayName, name);
        return (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), path);
    }

    internal static LogFile[] EnumerateLogs() => Directory.Exists(DirectoryDisplayName)
        ? Directory.EnumerateFiles(DirectoryDisplayName, "SDA.Next-*.log")
            .Order(StringComparer.Ordinal).Select(path => new LogFile(Path.GetFileName(path), path)).ToArray()
        : [];

    internal static Stream OpenRead(string location) =>
        new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    internal static void Delete(string location) => File.Delete(location);
}
#endif
