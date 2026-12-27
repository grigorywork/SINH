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
        Width = 700; Height = 530; MinWidth = 470; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 0) };
        var layout = new DockPanel();
        Content = layout;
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
        var question = new TextBlock { Text = "Из какой папки взять файлы для обновления?",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 16) };
        question.SetResourceReference(ForegroundProperty, "Muted");
        question.SetResourceReference(FontSizeProperty, "BodyFontSize");
        panel.Children.Add(question);

        void Choice(bool fromDestination)
        {
            var fromUsb = usb == (fromDestination ? UsbSide.Destination : UsbSide.Source);
            var caption = usb == null ? (fromDestination ? "Копировать из B · B → A" : "Копировать из A · A → B")
                : fromUsb ? "С флешки на компьютер" : "С компьютера на флешку";
            var from = fromDestination ? destination : source;
            var to = fromDestination ? source : destination;
            var content = new DockPanel();
            FrameworkElement icon = usb == null ? ActionContent.Icon(PackIconKind.FolderOutline, 25) :
                new DeviceGlyph { Width = 25, Height = 25, Usb = fromUsb };
            if (usb == null) icon.SetResourceReference(ForegroundProperty, "ActionText");
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 16, 0),
                Child = icon, VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "BadgeFill");
            content.Children.Add(badge);
            var next = ActionContent.Icon(PackIconKind.ChevronRight);
            next.SetResourceReference(ForegroundProperty, "ActionText");
            DockPanel.SetDock(next, Dock.Right);
            content.Children.Add(next);
            var labels = new StackPanel();
            var name = new TextBlock { Text = Localizer.T(caption), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            name.SetResourceReference(FontSizeProperty, "RowTitleFontSize");
            labels.Children.Add(name);
            var paths = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var path in new[] { from, to })
            {
                var line = new DockPanel();
                if (path == to)
                {
                    var arrow = ActionContent.Icon(PackIconKind.ArrowRight, 16);
                    arrow.Margin = new Thickness(10, 0, 10, 0);
                    arrow.VerticalAlignment = VerticalAlignment.Top;
                    arrow.SetResourceReference(ForegroundProperty, "ActionText");
                    line.Children.Add(arrow);
                }
                var text = new TextBlock { TextWrapping = TextWrapping.Wrap, ToolTip = path };
                text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Source = path });
                text.SetResourceReference(ForegroundProperty, "Muted");
                line.Children.Add(text);
                paths.Children.Add(line);
            }
            labels.Children.Add(paths);
            content.Children.Add(labels);
            var choice = new Button { Content = content, Height = double.NaN, MinHeight = 86, Padding = new Thickness(17, 10, 17, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 8) };
            choice.SetResourceReference(BorderBrushProperty, "ControlLine");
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
        later.SetResourceReference(StyleProperty, "QuietAction");
        later.Margin = new Thickness(24, 6, 24, 20);
        DockPanel.SetDock(later, Dock.Bottom);
        layout.Children.Add(later);
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        ContentRendered += (_, _) => later.Focus();
    }
}
