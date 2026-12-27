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
        var entry = new Grid();
        row.Children.Add(entry);
        entry.Children.Add(input);

        // Only shorten overflowing display text. Editing, selection and the tooltip use the full path.
        var preview = new TextBlock
        {
            IsHitTestVisible = false, Margin = input.Padding, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
        };
        preview.SetResourceReference(TextBlock.FontSizeProperty, "LabelFontSize");
        entry.Children.Add(preview);
        void RefreshPreview()
        {
            var show = input.IsVisible && !input.IsKeyboardFocusWithin && input.ExtentWidth > input.ViewportWidth + 1;
            preview.Text = show ? PairViewModel.CompactPath(input.Text) : "";
            preview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            input.Opacity = show ? 0 : 1;
        }
        input.IsKeyboardFocusWithinChanged += (_, _) => RefreshPreview();
        input.IsVisibleChanged += (_, _) => RefreshPreview();
        input.TextChanged += (_, _) => RefreshPreview();
        input.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) RefreshPreview();
        }), true);
    }

    internal void ShowUsb(bool usb) => glyph.Usb = usb;
}
