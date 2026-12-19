using System.Windows;
using Sinh.Settings;
using System.Windows.Controls;

namespace Sinh.App;

public sealed class DirectionWindow : Window
{
    public bool UseDestination { get; private set; }
    public DirectionWindow(UsbSide side = UsbSide.Destination, string? changedFolder = null)
    {
        Title = Localizer.T("SITHI — выбрать направление"); Width = 620; Height = 360; MinWidth = 480; MinHeight = 280; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var p = new StackPanel { Margin = new Thickness(24) }; Content = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var heading = new TextBlock { Text = Localizer.T(side == UsbSide.Destination ? "Изменилась копия на USB" : "Изменилась копия на компьютере"), TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(TextBlock.FontSizeProperty, "SectionFontSize"); p.Children.Add(heading);
        if (changedFolder != null)
            p.Children.Add(new TextBlock { Text = changedFolder, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        p.Children.Add(new TextBlock { Text = Localizer.T("Изменения появились в папке назначения после последней синхронизации. Выберите, из какой папки копировать."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 24) });
        var buttons = new WrapPanel(); p.Children.Add(buttons);
        var usb = new Button { Content = Localizer.T(side == UsbSide.Destination ? "По USB · B → A" : "По компьютеру · B → A") }; usb.Click += (_, _) => { UseDestination = true; DialogResult = true; }; buttons.Children.Add(usb);
        var pc = new Button { Content = Localizer.T(side == UsbSide.Destination ? "По компьютеру · A → B" : "По USB · A → B") }; pc.Click += (_, _) => { UseDestination = false; DialogResult = true; }; buttons.Children.Add(pc);
        buttons.Children.Add(new Button { Content = Localizer.T("Позже"), IsCancel = true, Margin = new Thickness(0, 8, 0, 0) });
    }
}
