using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;

namespace Sinh.App;

internal static class ActionContent
{
    internal static PackIcon Icon(PackIconKind kind, double size = 20) =>
        new() { Kind = kind, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

    internal static Button Button(string caption, PackIconKind kind, bool primary = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Icon(kind));
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        label.SetBinding(TextBlock.TextProperty, Localizer.Translation(caption));
        row.Children.Add(label);
        var button = new Button { Content = row };
        if (primary) button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryAction");
        button.SetBinding(AutomationProperties.NameProperty, Localizer.Translation(caption));
        return button;
    }
}
