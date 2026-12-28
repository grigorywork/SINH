namespace Sinh.App;

internal static partial class UI
{
    internal static SectionPanel Section(string name,MaterialIconKind icon,Func<Control> build,bool open=false) => new(name,icon,build,open);
}

internal sealed class SectionPanel : Border
{
    private readonly Func<Control> build;
    private readonly Border area = new() { Padding=new(16,3,16,16),IsVisible=false };
    private readonly MaterialIcon arrow = UI.Icon(MaterialIconKind.ChevronDown,21,Muted);
    internal bool IsExpanded
    {
        get=>area.IsVisible;
        set
        {
            if(value && area.Child==null) { area.Child=build(); Reveal(area.Child); }
            area.IsVisible=value;
            arrow.Kind=value?MaterialIconKind.ChevronUp:MaterialIconKind.ChevronDown;
        }
    }
    internal SectionPanel(string name,MaterialIconKind icon,Func<Control> build,bool open)
    {
        this.build=build;
        Background=PanelFill;BorderBrush=Line;CornerRadius=new(9);BorderThickness=new(1);
        var trigger=Btn(name,click:()=>IsExpanded=!IsExpanded,flat:true);
        trigger.HorizontalAlignment=HorizontalAlignment.Stretch;trigger.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        trigger.MinHeight=50;trigger.Padding=new(14,8);
        trigger.Content=GridOf("34,*,24",UI.Icon(icon,21,Accent),Text(T(name),16,Ink,false,true),arrow);
        Child=Stack(0,trigger,area);
        IsExpanded=open;
    }
}
