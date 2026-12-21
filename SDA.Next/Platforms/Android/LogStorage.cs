#if ANDROID
using Android.App;
using Android.Content;
using Android.Provider;

namespace SdaNext;

internal static class LogStorage
{
    private const string RelativeDirectory = "Download/SDA.Next/Logs/";
    private static ContentResolver Resolver => Application.Context.ContentResolver!;

    internal static string DirectoryDisplayName => "Download/SDA.Next/Logs";

    private static string LegacyDirectory => Path.Combine(
        global::Android.OS.Environment.GetExternalStoragePublicDirectory(
            global::Android.OS.Environment.DirectoryDownloads)!.AbsolutePath, "SDA.Next", "Logs");

    internal static (Stream Stream, string Location) Create(string name)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            Directory.CreateDirectory(LegacyDirectory);
            var path = Path.Combine(LegacyDirectory, name);
            return (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), path);
        }

        using var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, name);
        values.Put(MediaStore.IMediaColumns.MimeType, name.EndsWith(".zip", StringComparison.Ordinal)
            ? "application/zip" : "text/plain");
        values.Put(MediaStore.IMediaColumns.RelativePath, RelativeDirectory);
        var uri = Resolver.Insert(MediaStore.Downloads.ExternalContentUri!, values)
            ?? throw new IOException("无法在 Download 目录创建日志文件。");
        try
        {
            var stream = Resolver.OpenOutputStream(uri, "w")
                ?? throw new IOException("无法打开 Download 目录中的日志文件。");
            return (stream, uri.ToString()!);
        }
        catch
        {
            Resolver.Delete(uri, null, null);
            throw;
        }
    }

    internal static LogFile[] EnumerateLogs()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
            return Directory.Exists(LegacyDirectory)
                ? Directory.EnumerateFiles(LegacyDirectory, "SDA.Next-*.log").Order(StringComparer.Ordinal)
                    .Select(path => new LogFile(Path.GetFileName(path), path)).ToArray()
                : [];

        using var cursor = Resolver.Query(MediaStore.Downloads.ExternalContentUri!,
            ["_id", MediaStore.IMediaColumns.DisplayName],
            "relative_path = ? AND _display_name LIKE ?", [RelativeDirectory, "SDA.Next-%.log"], "_id ASC");
        var files = new List<LogFile>();
        while (cursor?.MoveToNext() == true)
        {
            var uri = ContentUris.WithAppendedId(MediaStore.Downloads.ExternalContentUri!, cursor.GetLong(0));
            files.Add(new LogFile(cursor.GetString(1)!, uri!.ToString()!));
        }
        return files.ToArray();
    }

    internal static Stream OpenRead(string location) => OperatingSystem.IsAndroidVersionAtLeast(29)
        ? Resolver.OpenInputStream(global::Android.Net.Uri.Parse(location)!)
            ?? throw new IOException("无法读取已保存的日志文件。")
        : new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    internal static void Delete(string location)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            Resolver.Delete(global::Android.Net.Uri.Parse(location)!, null, null);
        else
            File.Delete(location);
    }
}
#endif
