using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using Sinh.Settings;

namespace Sinh.App;

public sealed class DirectionWindow : SithiWindow
{
    public bool UseDestination { get; private set; }

    public DirectionWindow(string source, string destination, UsbSide? usb = null)
    {
        Title = Localizer.T("SITHI — выбрать направление");
        Width = 700; Height = 490; MinWidth = 470; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var heading = new DockPanel();
        var warning = ActionContent.Icon(PackIconKind.FileEditOutline, 28);
        warning.SetResourceReference(ForegroundProperty, "WarningInk");
        warning.Margin = new Thickness(0, 0, 12, 0);
        heading.Children.Add(warning);
        var title = new TextBlock { Text = Localizer.T(usb switch
        {
            UsbSide.Destination => "На флешке изменились файлы",
            UsbSide.Source => "На компьютере изменились файлы",
            _ => "Изменилась папка B"
        }), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(FontSizeProperty, "SectionFontSize");
        heading.Children.Add(title);
        panel.Children.Add(heading);
        panel.Children.Add(new TextBlock { Text = "Из какой папки взять файлы для обновления?",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16) });

        void Choice(bool fromDestination)
        {
            var fromUsb = usb == (fromDestination ? UsbSide.Destination : UsbSide.Source);
            var caption = usb == null ? (fromDestination ? "Копировать из B · B → A" : "Копировать из A · A → B")
                : fromUsb ? "С флешки на компьютер" : "С компьютера на флешку";
            var from = fromDestination ? destination : source;
            var to = fromDestination ? source : destination;
            var content = new DockPanel();
            var icon = ActionContent.Icon(usb == null ? PackIconKind.FolderOutline :
                fromUsb ? PackIconKind.Usb : PackIconKind.Monitor, 26);
            icon.Margin = new Thickness(0, 0, 16, 0);
            content.Children.Add(icon);
            var labels = new StackPanel();
            labels.Children.Add(new TextBlock { Text = Localizer.T(caption), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var path in new[] { from, to })
            {
                var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                line.Children.Add(new TextBlock { Text = path == from ? "  " : "→ ", Width = 22 });
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, ToolTip = path };
                text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Source = path });
                text.SetResourceReference(ForegroundProperty, "Muted");
                line.Children.Add(text);
                labels.Children.Add(line);
            }
            content.Children.Add(labels);
            var choice = new Button { Content = content, Height = double.NaN, Padding = new Thickness(16, 12, 16, 12),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 8) };
            choice.SetResourceReference(BackgroundProperty, "Panel");
            choice.SetResourceReference(ForegroundProperty, "Ink");
            AutomationProperties.SetName(choice, Localizer.T(caption));
            AutomationProperties.SetHelpText(choice, from + " → " + to);
            choice.Click += (_, _) => { UseDestination = fromDestination; DialogResult = true; };
            panel.Children.Add(choice);
        }
        Choice(true);
        Choice(false);
        var later = new Button { Content = "Решить позже", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(later);
        ContentRendered += (_, _) => later.Focus();
    }
}
