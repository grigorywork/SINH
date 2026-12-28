using Sinh.Settings;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Media.Immutable;

namespace Sinh.App;

internal static partial class UI
{
    internal static readonly Dictionary<string,string> Fonts = new()
    {
        ["roboto"]="Roboto",["open_sans"]="Open Sans",["montserrat"]="Montserrat",["inter"]="Inter",
        ["pt_sans"]="PT Sans",["nunito"]="Nunito",["rubik"]="Rubik",["manrope"]="Manrope",
        ["playfair"]="Playfair Display",["merriweather"]="Merriweather"
    };
    internal static IBrush Brush(string color) => new ImmutableSolidColorBrush(Color.Parse(color));
    internal static IBrush Surface = null!, PanelFill = null!, FieldFill = null!, Ink = null!, Muted = null!, Line = null!,
        Accent = null!, AccentInk = null!, AccentLine = null!, Good = null!, Warn = null!, Selection = null!, Focus = null!;
    internal static bool Dark;
    internal static FontFamily Font = FontFamily.Default;
    internal static double Scale = 1;
    internal static void Use(Appearance a, bool dark)
    {
        Dark = dark;
        Scale = a.Scale;
        var graphite = a.Theme == Theme.Graphite;
        var warm = a.Theme == Theme.WarmLight;
        Surface = Brush(graphite ? "#1e2429" : warm ? "#f6f3eb" : dark ? "#181b27" : "#f5f6fa");
        PanelFill = Brush(graphite ? "#252c33" : warm ? "#fffefb" : dark ? "#222635" : "#ffffff");
        FieldFill = Brush(dark ? "#1a1e2b" : "#f8fafe");
        Ink = Brush(dark ? "#f2f5fc" : "#202235");
        Muted = Brush(dark ? "#b6bfd3" : "#555d74");
        Line = Brush(dark ? "#434d63" : "#b9c3cf");
        Selection = Brush(dark ? "#293346" : "#e0f0f9");
        Accent = Brush(a.Accent switch
        {
            "Purple" => dark ? "#b7a5ff" : "#6846c0", "Blue" => dark ? "#80bdff" : "#2357b7",
            "Green" => dark ? "#65e1ae" : "#146646", "Orange" => dark ? "#ffb570" : "#954400",
            "Pink" => dark ? "#ffa9d3" : "#a02561", "Teal" => dark ? "#71e5ea" : "#00696a",
            _ => graphite || warm ? dark ? "#76e5cf" : "#087977" : dark ? "#57ddfc" : "#006782"
        });
        AccentInk = Brush(dark ? "#071d2b" : "#ffffff");
        AccentLine = a.Accent == "Theme" ? Brush(dark ? "#438bad" : "#35809a") : Accent;
        Good = Brush(dark ? "#76e3c0" : "#075e47");
        Warn = Brush(dark ? "#ffca79" : "#834100");
        Focus = Brush(dark ? "#ac92ff" : "#514198");
        var key = a.Font.StartsWith("builtin:") ? a.Font[8..] : "";
        Font = Fonts.TryGetValue(key,out var name) ? new FontFamily($"avares://SITHI/Fonts/{key}#{name}") :
            a.Font switch { "System" or "system:sans" => FontFamily.Default, "system:serif" => new("DejaVu Serif"),
                "system:mono" => new("DejaVu Sans Mono"), "system:hand" => new("Comic Sans MS"), _ => new(a.Font) };
    }
    internal static string L(string ru,string en) => Localizer.Current.Language == "en" ? en : ru;
    internal static TextBlock Text(string text, double size = 14, IBrush? color = null, bool bold = false, bool wrap = false) => new()
    {
        Text = text, Foreground = color ?? Ink, FontFamily = Font, FontSize = size * Scale,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
    };
    internal static MaterialIcon Icon(MaterialIconKind kind,double size=20,IBrush? color=null) => new()
    {
        Kind = kind, Width = size, Height = size, Foreground = color ?? Accent, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center
    };
    internal static Control Device(bool usb, double size) => new Viewbox
    {
        Height = size, Width = size, VerticalAlignment = VerticalAlignment.Center,
        Child = new Avalonia.Controls.Shapes.Path
        {
            Stroke = Accent, StrokeThickness = 1.65, Width = 24, Height = 24,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Data = StreamGeometry.Parse(usb ?
                "M2,12 L5.3,5.2 Q5.8,4 7,4 H17 Q18.2,4 18.7,5.2 L22,12 V18 Q22,20 20,20 H4 Q2,20 2,18 Z M2,12 H22 M6,16 H6.1 M10,16 H10.1" :
                "M4,3 H20 Q22,3 22,5 V15 Q22,17 20,17 H4 Q2,17 2,15 V5 Q2,3 4,3 M12,17 V21 M8,21 H16")
        }
    };
    internal static T Hint<T>(T control, string label) where T:Control
    {
        ToolTip.SetTip(control,label);
        AutomationProperties.SetName(control,label);
        return control;
    }
    internal static StackPanel Stack(double gap,params Control[] items)
    {
        var stack = new StackPanel {Spacing=gap};
        foreach (var item in items) stack.Children.Add(item);
        return stack;
    }
    internal static StackPanel Row(double gap,params Control[] items)
    {
        var row = Stack(gap,items);
        row.Orientation = Orientation.Horizontal;
        row.VerticalAlignment = VerticalAlignment.Center;
        return row;
    }
    internal static WrapPanel Wrap(params Control[] items)
    {
        var panel = new WrapPanel();
        foreach (var item in items) { item.Margin = new Thickness(0,0,10,8); panel.Children.Add(item); }
        return panel;
    }
    internal static Grid GridOf(string columns,params Control[] items)
    {
        var grid = new Grid {ColumnDefinitions = new ColumnDefinitions(columns)};
        for(var i=0;i<items.Length;i++){ Grid.SetColumn(items[i],i); grid.Children.Add(items[i]); }
        return grid;
    }
    internal static Grid Lines(string rows,params Control[] items)
    {
        var grid = new Grid {RowDefinitions = new RowDefinitions(rows)};
        for(var i=0;i<items.Length;i++){ Grid.SetRow(items[i],i); grid.Children.Add(items[i]); }
        return grid;
    }
    internal static Border Card(Control child,double pad=14) => new()
    {
        Background=PanelFill,BorderBrush=Line,BorderThickness=new(1),CornerRadius=new(10),Child=child,Padding=new(pad)
    };
    internal static ScrollViewer Scroll(Control child) => new()
    {
        Content=child, VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
    };
    internal static Button Btn(string label,MaterialIconKind? icon=null,Action? click=null,bool primary=false,bool glyph=false,bool flat=false)
    {
        var title = T(label);
        var color = primary ? AccentInk : flat || icon != null ? Accent : Ink;
        var caption = Text(title,14,color,primary || title=="MSS9LN");
        var button = new Button
        {
            MinWidth=42, MinHeight=42, Padding=new Thickness(glyph ? 8 : 14,7),
            HorizontalContentAlignment=HorizontalAlignment.Center, VerticalContentAlignment=VerticalAlignment.Center,
            Content=icon == null ? caption : glyph ? Icon(icon.Value,20,color) : Row(8,Icon(icon.Value,19,color),caption),
            CornerRadius=new(8), BorderThickness=new(flat ? 0 : 1),
            Background=primary ? Accent : Brushes.Transparent, BorderBrush=primary ? Accent : icon != null ? AccentLine : Line,
            Foreground=color, Cursor=Cursor.Default
        };
        AutomationProperties.SetName(button,title);
        button.PropertyChanged+=(_,e)=>
        {
            if(e.Property==InputElement.IsEffectivelyEnabledProperty) button.Opacity=button.IsEffectivelyEnabled?1:.45;
        };
        if (glyph) ToolTip.SetTip(button,title);
        if (click != null) button.Click += (_,_) => click();
        button.PointerEntered += (_,_) => button.Background = primary ? Brush(Dark?"#98eaff":"#075174") : Selection;
        button.PointerExited += (_,_) => button.Background = primary ? Accent : Brushes.Transparent;
        return button;
    }
    internal static void OnClick(Button button,Func<Task> run)
    {
        button.Click += async (_,_) =>
        {
            if (!button.IsEnabled) return;
            button.IsEnabled = false;
            try { await run(); }
            catch(Exception e) { DesktopUi.Error(e); }
            finally { button.IsEnabled = true; }
        };
    }
    internal static CheckBox Check(string label,bool value) => new()
    {
        Content=Text(T(label),14,Ink,false,true), IsChecked=value, MinHeight=40, VerticalContentAlignment=VerticalAlignment.Center
    };
    internal static TextBox EntryBox(string text,string name) => Hint(new TextBox
    {
        Text=text, Background=FieldFill, Foreground=Ink, CornerRadius=new(9), BorderBrush=Line, BorderThickness=new(1),
        MinHeight=46, Padding=new(11,7), VerticalContentAlignment=VerticalAlignment.Center
    },T(name));
    internal static ComboBox Choice(IEnumerable<string> items,int index,string name) => Hint(new ComboBox
    {
        ItemsSource=items.ToArray(), SelectedIndex=index, HorizontalAlignment=HorizontalAlignment.Stretch, MinHeight=46,
        Padding=new(12,7), Background=FieldFill, Foreground=Ink, BorderBrush=Line, CornerRadius=new(9)
    },T(name));
    internal static StackPanel Labelled(string name,Control field) => Stack(6,Text(T(name),14,Muted),field);
    internal static void Reveal(Control target)
    {
        if (!WindowMotion.Enabled) return;
        target.Opacity = .68;
        target.Transitions = new Transitions { new DoubleTransition
        {Property=Visual.OpacityProperty, Duration=TimeSpan.FromMilliseconds(150), Easing=new CubicEaseOut()} };
        target.Opacity = 1;
    }
}
