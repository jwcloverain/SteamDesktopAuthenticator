using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Material3.Avalonia.Attached.Controls;

namespace SdaNext;

public partial class AuthenticatorView
{
    private void UpdatePaletteAvailability()
    {
        var dark = Application.Current is App { IsDarkTheme: true };
        PaletteButton.IsEnabled = libraryReady && !dark;
        PaletteHint.IsVisible = dark;
    }

    private async void PaletteClick(object? sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (Application.Current is not App app || !libraryReady || app.IsDarkTheme) return;
        var current = store.Options.ThemeColor ?? App.DefaultThemeColor;
        string? color;
        if (Root is Window owner)
        {
            var dialog = new Window
            {
                Title = "调色盘",
                Width = 340,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var body = new StackPanel { Spacing = 14 };
            var actions = new WrapPanel { ItemSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            BuildPalette(current, value => dialog.Close(value), body, actions);
            body.Children.Add(actions);
            dialog.Content = new Border { Padding = new Thickness(22), Child = body };
            color = await dialog.ShowDialog<string?>(owner);
        }
        else
        {
            color = await Dialog<string>("调色盘", "", (finish, body, actions) =>
                BuildPalette(current, finish, body, actions));
        }

        if (color == null || app.IsDarkTheme) return;
        store.SaveThemeColor(color);
        app.ApplyThemeColor(color);
        SetStatus("主题颜色已保存。");
    });

    private static Control BuildPalette(string current, Action<string?> finish, StackPanel body, WrapPanel actions)
    {
        var swatches = new WrapPanel { ItemSpacing = 5, LineSpacing = 5 };
        (string Name, string Hex)[] choices =
        [
            ("紫色", App.DefaultThemeColor), ("蓝色", "#235BA9"), ("青色", "#087580"),
            ("绿色", "#3B733C"), ("橙色", "#AB4F17"), ("红色", "#AD3E48"),
            ("粉色", "#A03979"), ("灰蓝色", "#52647A")
        ];
        var input = new TextBox { Classes = { "outlinedField" }, Text = current, PlaceholderText = "#RRGGBB" };
        TextFieldAssist.SetLabel(input, "主题颜色");
        AutomationProperties.SetName(input, "主题颜色十六进制值");
        foreach (var (name, hex) in choices)
        {
            var swatch = new Border
            {
                Width = 23, Height = 23, CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.Parse(hex))
            };
            var button = new Button { Content = swatch, Padding = new Thickness(4), MinWidth = 32 };
            ToolTip.SetTip(button, name);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => input.Text = hex;
            swatches.Children.Add(button);
        }

        var preview = new Border { Height = 32, CornerRadius = new CornerRadius(8) };
        AutomationProperties.SetName(preview, "颜色预览");
        var accept = ChoiceButton("确定", true);
        accept.IsDefault = true;
        var cancel = ChoiceButton("取消");
        cancel.IsCancel = true;
        accept.Click += (_, _) => finish(input.Text?.Trim().ToUpperInvariant());
        cancel.Click += (_, _) => finish(null);
        void UpdatePreview()
        {
            var text = input.Text?.Trim();
            Color color = default;
            bool valid = text is { Length: 7 } && text[0] == '#' && Color.TryParse(text, out color);
            accept.IsEnabled = valid;
            preview.Background = valid ? new SolidColorBrush(color) : Brushes.Transparent;
        }
        input.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        body.Children.Add(swatches);
        body.Children.Add(input);
        body.Children.Add(preview);
        actions.Children.Add(cancel);
        actions.Children.Add(accept);
        return input;
    }
}
