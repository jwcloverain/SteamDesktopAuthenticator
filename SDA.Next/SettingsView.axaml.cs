using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.LogicalTree;

namespace SdaNext;

internal sealed partial class SettingsView : UserControl
{
    private AccountStore.Settings? loadedSettings;
    private bool loading;

    public SettingsView()
    {
        InitializeComponent();
        AppearanceMode.SelectionChanged += (_, _) => NotifySettingsChanged();
        CloseBehavior.SelectionChanged += (_, _) => NotifySettingsChanged();
        Periodic.IsCheckedChanged += (_, _) =>
        {
            UpdatePollingOptions();
            NotifySettingsChanged();
        };
    }

    internal event EventHandler? SettingsChanged;

    internal void LoadSettings(AccountStore.Settings settings, bool isLocked, bool canEditAppearance)
    {
        loading = true;
        try
        {
            loadedSettings = settings;
            PollingOptions.Content = null;
            PollingSettings.IsEnabled = !isLocked;
            Periodic.IsChecked = PollingCard.IsVisible && settings.PeriodicChecking;
            AppearanceMode.SelectedIndex = settings.ThemeMode switch { "light" => 1, "dark" => 2, _ => 0 };
            CloseBehavior.SelectedIndex = settings.CloseToTray ? 0 : 1;
            WindowSettings.IsEnabled = canEditAppearance;
            AppearanceMode.IsEnabled = canEditAppearance;
            UpdatePollingOptions();
        }
        finally
        {
            loading = false;
        }
    }

    internal AccountStore.Settings ReadPollingSettings(AccountStore.Settings previous)
    {
        var enabled = Periodic.IsChecked == true;
        if (PollingOptions.Content == null) return previous with { PeriodicChecking = enabled };

        return previous with
        {
            PeriodicChecking = enabled,
            Interval = (int)(PollingOption<NumericUpDown>("Interval").Value ?? 5),
            CheckAll = PollingOption<CheckBox>("CheckAll").IsChecked == true,
            AutoMarket = PollingOption<CheckBox>("AutoMarket").IsChecked == true,
            AutoTrades = PollingOption<CheckBox>("AutoTrades").IsChecked == true
        };
    }

    private void UpdatePollingOptions()
    {
        var visible = loadedSettings != null && PollingSettings.IsEnabled && Periodic.IsChecked == true;
        if (visible && PollingOptions.Content == null && loadedSettings is { } settings)
        {
            var template = (IDataTemplate)this.FindResource("PollingOptionsTemplate")!;
            PollingOptions.Content = template.Build(null);
            var interval = PollingOption<NumericUpDown>("Interval");
            interval.Value = settings.Interval;
            interval.ValueChanged += (_, _) => NotifySettingsChanged();
            BindPollingOption("CheckAll", settings.CheckAll);
            BindPollingOption("AutoMarket", settings.AutoMarket);
            BindPollingOption("AutoTrades", settings.AutoTrades);
        }
        PollingOptions.IsVisible = visible;
    }

    private void NotifySettingsChanged()
    {
        if (!loading) SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BindPollingOption(string name, bool enabled)
    {
        var option = PollingOption<CheckBox>(name);
        option.IsChecked = enabled;
        option.IsCheckedChanged += (_, _) => NotifySettingsChanged();
    }

    private T PollingOption<T>(string name) where T : Control =>
        ((Control)PollingOptions.Content!).GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);
}
