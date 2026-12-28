using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Platform;

namespace Sinh.App;

public class Shell : Window
{
    private readonly Border frame = new() { BorderThickness = new(1), CornerRadius = new(14), ClipToBounds=true };
    protected readonly Border Body = new() {Padding=new(24,18,24,18)};
    private readonly string caption;
    private readonly bool main;
    private readonly ContentControl header = new();
    internal Shell(string name,int width,int height,bool main=false)
    {
        this.main=main;
        caption=name;
        Icon=App.Mark; Width=width; Height=height; MinWidth=main ? 720:460; MinHeight=360;
        WindowStartupLocation=main ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        SystemDecorations=SystemDecorations.None;
        Background=Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent,WindowTransparencyLevel.None];
        header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        header.VerticalContentAlignment = VerticalAlignment.Stretch;
        frame.Child=Lines("66,*",header,Body);
        Content=frame;
        ApplyFrame();
        Opened += (_,_) =>
        {
            if (Screens.ScreenFromWindow(this) is { } display)
            {
                var size = display.WorkingArea.Size.ToSize(display.Scaling);
                MinWidth=Math.Min(MinWidth,size.Width);
                MinHeight=Math.Min(MinHeight,size.Height);
                Width=Math.Min(Width,size.Width); Height=Math.Min(Height,size.Height);
                // CenterScreen uses the requested size before we clamp it on small displays.
                var area=display.WorkingArea;
                var right=Math.Max(area.X,area.Right-(int)Math.Ceiling(Width*display.Scaling));
                var bottom=Math.Max(area.Y,area.Bottom-(int)Math.Ceiling(Height*display.Scaling));
                Position=new PixelPoint(Math.Clamp(Position.X,area.X,right),Math.Clamp(Position.Y,area.Y,bottom));
            }
            Reveal(Body);
        };
        if (!main) KeyDown += (_,args) => { if(args.Key == Key.Escape && !args.Handled) Close(); };
        PointerMoved += (_,e) =>
        {
            var edge = Edge(e.GetPosition(this));
            var cursor = edge switch
            {
                WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
                WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
                WindowEdge.NorthEast or WindowEdge.SouthWest => StandardCursorType.TopRightCorner,
                WindowEdge.NorthWest or WindowEdge.SouthEast => StandardCursorType.TopLeftCorner,
                _ => StandardCursorType.Arrow
            };
            if (cursor != lastCursor) { Cursor = new Cursor(cursor); lastCursor=cursor; }
        };
        AddHandler(PointerPressedEvent, (_,e) =>
        {
            if (Edge(e.GetPosition(this)) is { } edge && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            { BeginResizeDrag(edge,e); e.Handled=true; }
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }
    private StandardCursorType lastCursor;
    private WindowEdge? Edge(Point p)
    {
        if(WindowState == WindowState.Maximized) return null;
        var x = p.X < 6 ? -1 : p.X > Bounds.Width-6 ? 1 : 0;
        var y = p.Y < 6 ? -1 : p.Y > Bounds.Height-6 ? 1 : 0;
        return (x,y) switch
        {
            (-1,-1)=>WindowEdge.NorthWest,(0,-1)=>WindowEdge.North,(1,-1)=>WindowEdge.NorthEast,
            (-1,0)=>WindowEdge.West,(1,0)=>WindowEdge.East,(-1,1)=>WindowEdge.SouthWest,
            (0,1)=>WindowEdge.South,(1,1)=>WindowEdge.SouthEast,_=>null
        };
    }
    private void Maximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal:WindowState.Maximized;
        frame.CornerRadius = new(WindowState == WindowState.Maximized ? 0 : 14);
    }
    internal void RefreshPower()
    {
        var a = App.SettingsStore.Current.Appearance;
        frame.Background=Surface;
        if(!a.Glass || WindowMotion.ConserveEnergy) return;
        frame.Background=GlassBrush(a);
    }
    internal static IBrush GlassBrush(Sinh.Settings.Appearance a)
    {
        var tint = a.Tint switch
        {
            "Blue" => "#3288FF","Lilac" => "#8D5DF4","Green" => "#41B591","Amber" => "#FFB54A",
            "Pink" => "#FD75B5", "Teal" => "#14C4B4", "Graphite" => "#8894AE",_=>"#599BCD"
        };
        var baseColor = ((ISolidColorBrush)Surface).Color;
        var influence = (.04 + a.Transparency/650) * (1-a.Frost/160);
        var other = Color.Parse(tint);
        byte Blend(byte x,byte y) => (byte)(x*(1-influence)+y*influence);
        var shade = Color.FromRgb(Blend(baseColor.R,other.R),Blend(baseColor.G,other.G),Blend(baseColor.B,other.B));
        var gradient = new LinearGradientBrush {StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(1,1,RelativeUnit.Relative)};
        gradient.GradientStops.Add(new GradientStop(shade,0));
        gradient.GradientStops.Add(new GradientStop(baseColor,.64));
        gradient.GradientStops.Add(new GradientStop(a.Background=="Stripes"?shade:baseColor,1));
        return a.Background=="Solid" ? new SolidColorBrush(shade) : gradient;
    }
    internal void ApplyFrame()
    {
        Title=T(caption);
        FontFamily=UI.Font;
        FontSize=14*UI.Scale;
        Foreground=Ink;
        frame.BorderBrush=Line;
        RefreshPower();
        var logo = new Image {Source=App.Logo,Width=29,Height=29};
        RenderOptions.SetBitmapInterpolationMode(logo, BitmapInterpolationMode.HighQuality);
        var name = Row(11,logo,Text(Title,20,Ink,true));
        var drag = new Border { Background=Brushes.Transparent,Child=name };
        drag.PointerPressed += (_,e) =>
        {
            if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if(e.ClickCount==2) Maximize(); else BeginMoveDrag(e);
        };
        var buttons=Row(1);
        if(main)
        {
            var gear=Btn("Настройки SITHI",MaterialIconKind.CogOutline,()=>App.Main.Model.Settings.Execute(null),glyph:true,flat:true);
            gear.Margin=new(0,0,10,0);
            buttons.Children.Add(gear);
        }
        void CaptionButton(string label,MaterialIconKind icon,Action action)
        {
            var b=Btn(label,icon,action,glyph:true,flat:true);
            b.Content=UI.Icon(icon,17,Muted);
            buttons.Children.Add(b);
        }
        CaptionButton("Свернуть", MaterialIconKind.WindowMinimize,()=> WindowState=WindowState.Minimized);
        CaptionButton("Развернуть", MaterialIconKind.WindowMaximize,Maximize);
        CaptionButton("Закрыть", MaterialIconKind.Close,Close);
        header.Content=new Border {Padding=new(22,0,10,0),BorderBrush=Line,BorderThickness=new(0,0,0,1),Child=GridOf("*,Auto",drag,buttons)};
    }
}
