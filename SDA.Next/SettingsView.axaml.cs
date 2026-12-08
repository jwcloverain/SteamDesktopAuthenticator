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
