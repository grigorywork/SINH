using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Sinh.Core;

namespace Sinh.App;

internal sealed class FileTypesWindow : SithiWindow
{
    private static readonly (string Name, string[] Extensions)[] Types =
    [
        ("Excel", [".xls", ".xlsx", ".xlsm", ".xlsb"]),
        ("Word", [".doc", ".docx", ".docm", ".rtf"]),
        ("PDF", [".pdf"]),
        ("DWG", [".dwg"])
    ];

    internal string[] Selection { get; private set; } = [];

    internal FileTypesWindow(IReadOnlyList<string> current)
    {
        Title = Localizer.T("Типы файлов");
        SizeToContent = SizeToContent.Height;
        Width = 460;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = panel;
        panel.Children.Add(new TextBlock
        {
            Text = Localizer.T("Отметьте нужные типы. Пустой выбор — все файлы."),
            TextWrapping = TextWrapping.Wrap
        });
        var remaining = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = Types.Select(type =>
        {
            var choice = new CheckBox { Content = type.Name, IsChecked = type.Extensions.All(remaining.Contains) };
            if (choice.IsChecked == true) remaining.ExceptWith(type.Extensions);
            panel.Children.Add(choice);
            return (Choice: choice, type.Extensions);
        }).ToArray();
        var label = Localizer.T("Другие расширения");
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 4) });
        var custom = new TextBox { Text = string.Join(", ", remaining.Order(StringComparer.OrdinalIgnoreCase)) };
        AutomationProperties.SetName(custom, label);
        panel.Children.Add(custom);
        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(warning);
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(buttons);
        var apply = new Button { Content = Localizer.T("Сохранить"), IsDefault = true };
        buttons.Children.Add(apply);
        buttons.Children.Add(new Button { Content = Localizer.T("Отмена"), IsCancel = true });
        apply.Click += (_, _) =>
        {
            try
            {
                Selection = FileTypeFilter.Normalize(choices.Where(c => c.Choice.IsChecked == true).SelectMany(c => c.Extensions)
                    .Concat(custom.Text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)));
                DialogResult = true;
            }
            catch (ArgumentException ex) { warning.Text = Localizer.Error(ex); custom.Focus(); }
        };
    }
}
