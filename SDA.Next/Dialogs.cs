using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Material3.Avalonia.Attached.Controls;

namespace SdaNext;

public partial class AuthenticatorView
{
    private Action? closeOverlay;

    private static TextBlock Paragraph(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };

    private static Button ChoiceButton(string text, bool primary = false)
    {
        var button = new Button { Content = text };
        if (primary) button.Classes.Add("primary");
        return button;
    }

    private async Task<T?> Dialog<T>(
        string title, string description, Func<Action<T?>, StackPanel, WrapPanel, Control?> content)
        where T : class
    {
        var completion = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Finish(T? result)
        {
            if (completion.Task.IsCompleted) return;
            Overlay.IsVisible = false;
            Overlay.Child = null;
            closeOverlay = null;
            UpdateBackgroundInput();
            completion.SetResult(result);
        }

        var body = new StackPanel { Spacing = 12 };
        if (!string.IsNullOrWhiteSpace(description)) body.Children.Add(Paragraph(description));
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        Control? initialFocus = content(Finish, body, actions);
        var panel = new StackPanel
        {
            Spacing = 15,
            Children =
            {
                new TextBlock
                {
                    Text = title, FontSize = 23, FontWeight = FontWeight.SemiBold, LineHeight = 32,
                    TextWrapping = TextWrapping.Wrap
                },
                body,
                actions
            }
        };
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);
        Overlay.Child = new Border
        {
            Classes = { "card" }, Width = 455, MaxWidth = Math.Max(250, Bounds.Width - 32),
            MaxHeight = Math.Max(300, Bounds.Height - 32),
            Padding = new Thickness(23),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = panel }
        };
        closeOverlay = () => Finish(null);
        UpdateBackgroundInput();
        Overlay.IsVisible = true;
        initialFocus?.Focus();
        return await completion.Task;
    }

    private Task<string?> Choose(string title, string description, params (string Label, string Id)[] choices) =>
        Dialog<string>(title, description, (finish, _, actions) =>
        {
            foreach (var (label, id) in choices)
            {
                var button = ChoiceButton(label, actions.Children.Count == 0);
                button.Click += (_, _) => finish(id);
                actions.Children.Add(button);
            }

            if (choices.Length > 1 && choices.All(choice => choice.Id != "skip"))
            {
                var cancel = ChoiceButton("取消");
                cancel.Click += (_, _) => finish(null);
                actions.Children.Add(cancel);
                return cancel;
            }
            return choices.Length > 1 ? actions.Children.LastOrDefault() : actions.Children.FirstOrDefault();
        });

    private async Task<bool> Confirm(string title, string message, string label = "确定") =>
        await Choose(title, message, (label, "yes"), ("取消", "skip")) == "yes";

    private async Task Notice(string title, string description) =>
        await Choose(title, description, ("确定", "ok"));

    private async Task<string?> Input(string title, string text, string label, bool secret = false, bool allowBlank = false)
    {
        var values = await InputFields(title, text, [(label, "", secret, false)],
            result => !allowBlank && string.IsNullOrWhiteSpace(result[0]) ? $"请输入{label}。" : null);
        return values?[0];
    }

    private Task<string[]?> InputFields(
        string title, string description, (string Label, string Initial, bool Secret, bool ReadOnly)[] fields,
        Func<string[], string?> validate, string submit = "继续") =>
        Dialog<string[]>(title, description, (finish, body, actions) =>
        {
            var error = Paragraph("");
            error.IsVisible = false;
            error.Foreground = new SolidColorBrush(Color.Parse("#A32E4D"));
            var inputs = fields.Select(field =>
            {
                var text = new TextBox { Classes = { "outlinedField" }, Text = field.Initial, IsReadOnly = field.ReadOnly };
                TextFieldAssist.SetLabel(text, field.Label);
                AutomationProperties.SetName(text, field.Label);
                if (field.Secret) text.PasswordChar = '●';
                body.Children.Add(text);
                return text;
            }).ToArray();
            body.Children.Add(error);
            var accept = ChoiceButton(submit, true);
            void Submit()
            {
                var values = inputs.Select(input => input.Text ?? "").ToArray();
                var message = validate(values);
                if (message != null)
                {
                    error.Text = message;
                    error.IsVisible = true;
                    return;
                }
                foreach (var input in inputs) if (input.PasswordChar != default) input.Text = "";
                finish(values);
            }
            accept.Click += (_, _) => Submit();
            foreach (var input in inputs)
            {
                input.KeyDown += (_, args) =>
                {
                    if (args.Key != Key.Enter) return;
                    Submit();
                    args.Handled = true;
                };
            }
            var cancel = ChoiceButton("取消");
            cancel.Click += (_, _) => finish(null);
            actions.Children.Add(accept);
            actions.Children.Add(cancel);
            return inputs.FirstOrDefault(input => !input.IsReadOnly) ?? inputs[0];
        });
}
