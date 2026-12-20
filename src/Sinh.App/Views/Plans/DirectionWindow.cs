using System.Windows;
using System.Windows.Controls;

namespace Sinh.App;

public sealed class DirectionWindow : Window
{
    public bool UseDestination { get; private set; }
    public DirectionWindow(string source, string destination)
    {
        Title = Localizer.T("SITHI — выбрать направление"); Width = 620; Height = 360; MinWidth = 480; MinHeight = 280; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var heading = new TextBlock { Text = Localizer.T("Изменилась папка B"), TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(TextBlock.FontSizeProperty, "SectionFontSize");
        panel.Children.Add(heading);
        panel.Children.Add(new TextBlock { Text = destination, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        panel.Children.Add(new TextBlock { Text = Localizer.T("Исходная папка A"), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        panel.Children.Add(new TextBlock { Text = Localizer.T("Выберите, из какой папки копировать."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var buttons = new WrapPanel();
        panel.Children.Add(buttons);
        foreach (var (caption, useDestination) in new[] { ("Копировать из B · B → A", true), ("Копировать из A · A → B", false) })
        {
            var choice = new Button { Content = Localizer.T(caption) };
            choice.Click += (_, _) => { UseDestination = useDestination; DialogResult = true; };
            buttons.Children.Add(choice);
        }
        buttons.Children.Add(new Button { Content = Localizer.T("Позже"), IsCancel = true, Margin = new Thickness(0, 8, 0, 0) });
    }
}
