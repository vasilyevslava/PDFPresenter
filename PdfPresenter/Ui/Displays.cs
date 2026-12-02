using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Platform;

namespace PdfPresenter.Ui;

internal sealed record DisplayChoice(Screen Screen, string Label)
{
    private static readonly FuncDataTemplate<DisplayChoice> LabelTemplate = new((choice, _) =>
    {
        var text = new TextBlock { Text = choice?.Label, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(text, choice?.Label);
        return text;
    });

    public override string ToString() => Label;

    public static DisplayChoice[] For(Window window)
    {
        var home = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        return window.Screens.All.Select((screen, index) =>
            {
                var name = screen.IsPrimary ? $"Основной экран ({index + 1})" : $"Экран {index + 1}";
                return new DisplayChoice(screen, string.IsNullOrWhiteSpace(screen.DisplayName)
                    ? name
                    : $"{name} · {screen.DisplayName}");
            })
            .OrderBy(choice => choice.Screen.Equals(home))
            .ToArray();
    }

    public static Screen? Resolve(Window window, Screen? preferred)
    {
        var choices = For(window);
        return (choices.FirstOrDefault(choice => choice.Screen.Equals(preferred)) ?? choices.FirstOrDefault())?.Screen;
    }

    public static void Refresh(ComboBox selector, Window window)
    {
        selector.ItemTemplate ??= LabelTemplate;
        var selected = (selector.SelectedItem as DisplayChoice)?.Screen;
        var choices = For(window);
        if (selector.ItemsSource is DisplayChoice[] previous && choices.SequenceEqual(previous))
            return;
        selector.ItemsSource = choices;
        selector.SelectedItem = choices.FirstOrDefault(choice => choice.Screen.Equals(selected)) ?? choices.FirstOrDefault();
    }
}
