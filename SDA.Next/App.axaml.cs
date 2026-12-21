using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Material3.Avalonia.Theme;

namespace SdaNext;

public partial class App : Application
{
    internal const string DefaultThemeColor = "#6846AE";
    private string themeMode = "system";
    private string? themeColor;
    private (bool Dark, Color Color)? appliedAppearance;
    private ResourceDictionary? themeBrushes;

    internal bool IsDarkTheme => ActualThemeVariant == ThemeVariant.Dark;

    public override void Initialize()
    {
        var settings = AccountStore.ReadStartupSettings();
        AppLog.Initialize(settings?.LoggingEnabled == true);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception) AppLog.Error("Unhandled", exception);
        };
        TaskScheduler.UnobservedTaskException += (_, args) => AppLog.Error("Task", args.Exception);
        Dispatcher.UIThread.UnhandledException += (_, args) => AppLog.Error("UI", args.Exception);
        AvaloniaXamlLoader.Load(this);
        ActualThemeVariantChanged += (_, _) => ApplyThemeResources();
        if (PlatformSettings is { } platform)
            platform.ColorValuesChanged += OnSystemColorsChanged;
        ApplyAppearance(settings?.ThemeMode ?? "system", settings?.ThemeColor);
    }

    internal void ApplyAppearance(string mode, string? color)
    {
        themeMode = mode;
        themeColor = color;
        var previous = ActualThemeVariant;
        RequestedThemeVariant = mode switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => GetSystemTheme(PlatformSettings?.GetColorValues())
        };
        if (ActualThemeVariant == previous) ApplyThemeResources();
    }

    private static ThemeVariant GetSystemTheme(PlatformColorValues? colors) =>
        colors?.ThemeVariant == PlatformThemeVariant.Dark ? ThemeVariant.Dark : ThemeVariant.Light;

    private void OnSystemColorsChanged(object? sender, PlatformColorValues colors)
    {
        void Update()
        {
            if (themeMode is not ("light" or "dark"))
                RequestedThemeVariant = GetSystemTheme(colors);
        }
        if (Dispatcher.UIThread.CheckAccess()) Update();
        else Dispatcher.UIThread.Post(Update);
    }

    internal void ApplyThemeColor(string color)
    {
        themeColor = color;
        if (!IsDarkTheme) ApplyThemeResources();
    }

    private void ApplyThemeResources()
    {
        var dark = IsDarkTheme;
        var defaultColor = Color.Parse(DefaultThemeColor);
        var color = !dark && Color.TryParse(themeColor ?? DefaultThemeColor, out var parsed) && parsed.A == 255
            ? parsed : defaultColor;
        if (appliedAppearance == (dark, color)) return;

        if (Styles.OfType<MaterialTheme>().FirstOrDefault() is { } material)
        {
            material.Mode = dark ? ThemeMode.Dark : ThemeMode.Light;
            material.SourceColor = color;
        }

        var brushes = dark ? CreateDarkBrushes() : CreateLightBrushes(color, defaultColor);
        brushes["SystemAccentColor"] = dark ? Color.Parse("#D4BFFF") : color;
        // Populate the dictionary before attaching it so each color change invalidates resources only once.
        var merged = Resources.MergedDictionaries;
        if (themeBrushes == null)
            merged.Add(brushes);
        else
            merged[merged.IndexOf(themeBrushes)] = brushes;
        themeBrushes = brushes;
        appliedAppearance = (dark, color);
    }

    private static ResourceDictionary CreateLightBrushes(Color color, Color defaultColor)
    {
        var brushes = new ResourceDictionary();
        void SetBrush(string key, string original, Color changed) =>
            brushes[key] = new SolidColorBrush(color == defaultColor ? Color.Parse(original) : changed);
        var primary = Blend(color, Colors.Black, 0.32);
        if (Luminance(primary) > 0.183)
            primary = Blend(color, Colors.Black, 0.55);
        var highlight = Blend(color, Colors.White, 0.8);
        SetBrush("PurpleBrush", "#5B3E9E", primary);
        SetBrush("LavenderBrush", "#E7DDF9", highlight);
        SetBrush("PageBrush", "#F8F6FC", Blend(color, Colors.White, 0.95));
        SetBrush("SidebarBrush", "#F0ECF8", Blend(color, Colors.White, 0.91));
        SetBrush("CardBrush", "#FFFEFF", Blend(color, Colors.White, 0.99));
        SetBrush("LineBrush", "#E9E3F1", Blend(color, Colors.White, 0.86));
        SetBrush("InkBrush", "#1C162A", Blend(color, Colors.Black, 0.83));
        SetBrush("MutedBrush", "#60566E", Blend(color, Color.Parse("#555555"), 0.75));
        SetBrush("NavHoverBrush", "#EDE5F7", Blend(color, Colors.White, 0.86));
        SetBrush("NavPressedBrush", "#DDCFF4", Blend(color, Colors.White, 0.75));
        SetBrush("OnPrimaryBrush", "#FFFFFF", Colors.White);
        SetBrush("PrimaryFillBrush", "#5B3E9E", primary);
        return brushes;
    }

    private static ResourceDictionary CreateDarkBrushes()
    {
        var brushes = new ResourceDictionary();
        void Set(string key, string value) => brushes[key] = new SolidColorBrush(Color.Parse(value));
        Set("PageBrush", "#17141D");
        Set("SidebarBrush", "#211C2A");
        Set("CardBrush", "#262130");
        Set("LineBrush", "#42394F");
        Set("InkBrush", "#EEE8F5");
        Set("MutedBrush", "#C8BED5");
        Set("PurpleBrush", "#D4BFFF");
        Set("LavenderBrush", "#453462");
        Set("NavHoverBrush", "#342B43");
        Set("NavPressedBrush", "#4B3A66");
        Set("OnPrimaryBrush", "#28183E");
        Set("PrimaryFillBrush", "#D4BFFF");
        return brushes;
    }

    private static Color Blend(Color source, Color target, double amount) =>
        Color.FromRgb(
            (byte)Math.Round(source.R + (target.R - source.R) * amount),
            (byte)Math.Round(source.G + (target.G - source.G) * amount),
            (byte)Math.Round(source.B + (target.B - source.B) * amount));

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    public override void OnFrameworkInitializationCompleted()
    {
#if ANDROID
        if (ApplicationLifetime is IActivityApplicationLifetime activity)
            activity.MainViewFactory = () => new AuthenticatorView();
#else
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow(desktop, LaunchOptions.Parse(desktop.Args ?? []));
        }
#endif
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            singleView.MainView = new AuthenticatorView();
        base.OnFrameworkInitializationCompleted();
    }
}
