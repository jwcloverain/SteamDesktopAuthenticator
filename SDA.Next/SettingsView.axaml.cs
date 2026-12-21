using Avalonia.Controls;

namespace SdaNext;

internal sealed partial class SettingsView : UserControl
{
    private bool loading;

    public SettingsView()
    {
        InitializeComponent();
        AppearanceMode.SelectionChanged += (_, _) => NotifySettingsChanged();
        CloseBehavior.SelectionChanged += (_, _) => NotifySettingsChanged();
        LogRecording.IsCheckedChanged += (_, _) => NotifySettingsChanged();
    }

    internal event EventHandler? SettingsChanged;

    internal void LoadSettings(AccountStore.Settings settings, bool canEditAppearance)
    {
        loading = true;
        try
        {
            AppearanceMode.SelectedIndex = settings.ThemeMode switch { "light" => 1, "dark" => 2, _ => 0 };
            CloseBehavior.SelectedIndex = settings.CloseToTray ? 0 : 1;
            WindowSettings.IsEnabled = canEditAppearance;
            AppearanceMode.IsEnabled = canEditAppearance;
            LogRecording.IsChecked = settings.LoggingEnabled && AppLog.Enabled;
            LogRecording.IsEnabled = canEditAppearance;
            LogDirectory.Text = "保存目录 " + LogStorage.DirectoryDisplayName +
                (AppLog.LastError is { } error ? "\n日志写入失败，请重新开启日志。" + error : "");
        }
        finally
        {
            loading = false;
        }
    }

    private void NotifySettingsChanged()
    {
        if (!loading) SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

}
