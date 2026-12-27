using System.Windows;
using System.Windows.Controls;

namespace Sinh.App;

/// <summary>One rounded outline around the path, its device and the folder picker.</summary>
internal sealed class PathField : Border
{
    private readonly DeviceGlyph glyph = new() { Width = 21, Height = 21 };

    internal PathField(TextBox input, Button browse)
    {
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(9);
        MinHeight = 48;
        Padding = new Thickness(13, 2, 3, 2);
        SetResourceReference(BackgroundProperty, "FieldFill");
        SetResourceReference(BorderBrushProperty, "ControlLine");
        IsKeyboardFocusWithinChanged += (_, _) => SetResourceReference(BorderBrushProperty,
            IsKeyboardFocusWithin ? "FocusOutline" : "ControlLine");
        var row = new DockPanel();
        Child = row;
        row.Children.Add(glyph);
        DockPanel.SetDock(browse, Dock.Right);
        browse.SetResourceReference(StyleProperty, "LinkAction");
        browse.SetResourceReference(Control.ForegroundProperty, "Muted");
        browse.Margin = new Thickness(0);
        row.Children.Add(browse);
        input.MinHeight = 40;
        input.Background = System.Windows.Media.Brushes.Transparent;
        input.BorderThickness = new Thickness(0);
        input.Padding = new Thickness(10, 4, 6, 4);
        row.Children.Add(input);
    }

    internal void ShowUsb(bool usb) => glyph.Usb = usb;
}
