using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Sinh.App;

/// <summary>Shared vector outlines for the welcome screen, drive groups and folder choices.</summary>
public sealed class DeviceGlyph : Viewbox
{
    private static readonly Geometry Monitor = Outline("M4,3 H20 Q22,3 22,5 V15 Q22,17 20,17 H4 Q2,17 2,15 V5 Q2,3 4,3 M12,17 V21 M8,21 H16");
    private static readonly Geometry Drive = Outline("M2,12 L5.3,5.2 Q5.8,4 7,4 H17 Q18.2,4 18.7,5.2 L22,12 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,12 H22 M6,16 H6.1 M10,16 H10.1");
    private readonly Path outline = new()
    {
        Width = 24, Height = 24, Data = Monitor, StrokeThickness = 1.65,
        StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
    };

    public DeviceGlyph()
    {
        Child = outline;
        VerticalAlignment = VerticalAlignment.Center;
        outline.SetResourceReference(Shape.StrokeProperty, "ActionText");
    }

    public bool Usb
    {
        get => ReferenceEquals(outline.Data, Drive);
        set => outline.Data = value ? Drive : Monitor;
    }

    private static Geometry Outline(string definition)
    {
        var geometry = Geometry.Parse(definition);
        geometry.Freeze();
        return geometry;
    }
}
