#if !ANDROID
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using SkiaSharp;
using ZXing;
using ZXing.Common;
#endif

namespace SdaNext;

internal static class QrScanner
{
#if ANDROID
    public static Task<string?> ScanCameraAsync() =>
        MainActivity.Current?.ScanQrAsync()
        ?? Task.FromException<string?>(new InvalidOperationException("Android 活动尚未就绪。"));
#else
    public static string Decode(Stream image)
    {
        using var bitmap = SKBitmap.Decode(image) ?? throw new InvalidDataException("无法读取二维码图片。");
        return Decode(bitmap);
    }

    private static string Decode(SKBitmap bitmap)
    {
        using var gray = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Gray8, SKAlphaType.Opaque));
        using var source = bitmap.PeekPixels();
        using var pixmap = gray.PeekPixels();
        if (!source.ReadPixels(pixmap)) throw new InvalidDataException("无法读取图片像素。");
        var luminance = pixmap.GetPixelSpan().ToArray();
        return Decode(luminance, gray.Width, gray.Height, RGBLuminanceSource.BitmapFormat.Gray8);
    }

    private static string Decode(byte[] pixels, int width, int height, RGBLuminanceSource.BitmapFormat format)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true, TryInverted = true, PossibleFormats = [BarcodeFormat.QR_CODE]
            }
        };
        var source = new RGBLuminanceSource(pixels, width, height, format);
        foreach (var result in reader.DecodeMultiple(source) ?? [])
        {
            try
            {
                SteamAuth.LoginSessionConfirmationApi.ParseQrChallenge(result.Text);
                return result.Text;
            }
            catch (ArgumentException) { }
        }
        throw new InvalidDataException("未找到可识别的 Steam 登录二维码。");
    }

#if !ANDROID
    public static async Task<string> ScanScreen(Window window)
    {
        window.Hide();
        try
        {
            await Task.Delay(350);
            if (OperatingSystem.IsWindows())
                return await Task.Run(CaptureWindows);
            if (OperatingSystem.IsMacOS())
                return await CaptureWithTool(Enumerable.Range(1, Math.Max(1, window.Screens.All.Count))
                    .Select(index => ("/usr/sbin/screencapture", new[] { "-x", "-D", index.ToString() })));
            if (OperatingSystem.IsLinux())
                return await CaptureWithTool([
                    ("gnome-screenshot", ["-f"]),
                    ("spectacle", ["-b", "-n", "-o"]),
                    ("grim", []),
                    ("import", ["-window", "root"])
                ]);
            throw new InvalidOperationException("当前平台不支持截屏扫描。");
        }
        finally
        {
            window.Show();
            window.Activate();
        }
    }

    private static async Task<string> CaptureWithTool(IEnumerable<(string Executable, string[] Arguments)> tools)
    {
        var directory = Directory.CreateTempSubdirectory("sda-qr-");
        string temporary = Path.Combine(directory.FullName, "screen.png");
        var captured = false;
        try
        {
            foreach (var (executable, arguments) in tools)
            {
                File.Delete(temporary);
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false, CreateNoWindow = true
                };
                foreach (var argument in arguments) start.ArgumentList.Add(argument);
                start.ArgumentList.Add(temporary);
                try
                {
                    using var process = Process.Start(start);
                    if (process == null) continue;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    try { await process.WaitForExitAsync(timeout.Token); }
                    catch (OperationCanceledException)
                    {
                        process.Kill();
                        await process.WaitForExitAsync();
                        continue;
                    }
                    if (process.ExitCode != 0 || !File.Exists(temporary)) continue;
                    captured = true;
                    using var image = File.OpenRead(temporary);
                    try { return await Task.Run(() => Decode(image)); }
                    catch (InvalidDataException) when (OperatingSystem.IsMacOS()) { }
                }
                catch (Win32Exception)
                {
                    // Try the next screenshot backend when this tool is unavailable.
                }
            }
        }
        finally
        {
            File.Delete(temporary);
            directory.Delete();
        }
        if (captured) throw new InvalidDataException("未找到可识别的 Steam 登录二维码。");
        throw new InvalidOperationException("无法截取屏幕。请检查截屏权限和系统截图工具。");
    }

    private static string CaptureWindows()
    {
        int x = GetSystemMetrics(76);
        int y = GetSystemMetrics(77);
        int width = GetSystemMetrics(78);
        int height = GetSystemMetrics(79);
        nint desktop = GetDC(0);
        if (desktop == 0) throw new InvalidOperationException("无法读取 Windows 桌面。");
        nint memory = 0;
        nint dib = 0;
        nint previous = 0;
        try
        {
            memory = CreateCompatibleDC(desktop);
            if (memory == 0) throw new InvalidOperationException("无法创建屏幕截图。");
            var info = new BitmapInfo
            {
                Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = width, Height = -height, Planes = 1, BitCount = 32
            };
            dib = CreateDIBSection(desktop, ref info, 0, out var bits, 0, 0);
            if (dib == 0) throw new InvalidOperationException("无法创建屏幕截图。");
            previous = SelectObject(memory, dib);
            const uint capture = 0x00CC0020 | 0x40000000;
            if (previous == 0 || previous == -1 || !BitBlt(memory, 0, 0, width, height, desktop, x, y, capture))
                throw new InvalidOperationException("无法截取 Windows 桌面。");
            var pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return Decode(pixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(memory, previous);
            if (dib != 0) DeleteObject(dib);
            if (memory != 0) DeleteDC(memory);
            ReleaseDC(0, desktop);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest, int dx, int dy, int width, int height, nint source, int sx, int sy, uint operation);
#endif
#endif
}
