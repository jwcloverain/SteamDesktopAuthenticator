#if !ANDROID
using System.Security.Cryptography;
using System.Text;
using Avalonia;

namespace SdaNext;

internal sealed record LaunchOptions(string? EncryptionKey, bool Silent)
{
    public static LaunchOptions Parse(string[] args)
    {
        string? key = null;
        bool silent = false;
        for (int i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            if (argument is "-s" or "--silent") silent = true;
            else if (argument is "-k" or "--encryption-key" && i + 1 < args.Length) key = args[++i];
            else if (argument.StartsWith("--encryption-key=", StringComparison.Ordinal))
                key = argument["--encryption-key=".Length..];
        }
        return new LaunchOptions(key, silent);
    }
}

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var directory = Path.GetFullPath(AccountStore.DefaultDirectory);
        if (OperatingSystem.IsWindows()) directory = directory.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory)));
        using var instance = new Mutex(initiallyOwned: true, "SdaNext-" + hash, out bool firstInstance);
        if (!firstInstance)
        {
            var duplicate = BuildAvaloniaApp().SetupWithoutStarting();
            using var lifetime = new CancellationTokenSource();
            var window = new Avalonia.Controls.Window
            {
                Title = "Steam Desktop Authenticator",
                Width = 355, Height = 105,
                CanResize = false, WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen,
                Content = new Avalonia.Controls.TextBlock
                {
                    Text = "Steam Desktop Authenticator 已在运行。",
                    Margin = new Thickness(20),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                }
            };
            window.Closed += (_, _) => lifetime.Cancel();
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.MainLoop(lifetime.Token);
            GC.KeepAlive(duplicate);
            return;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
#if DEBUG
        builder.LogToTrace();
#endif
        if (OperatingSystem.IsWindows())
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        return builder;
    }
}
#endif
