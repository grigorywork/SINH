using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Styling;

namespace Sinh.App;

internal static class Signature
{
    private static int taps;
    private static WeakReference<Window>? open;
    internal static Button Button(Window owner)
    {
        var b=Hint(Btn("MSS9LN",flat:true),T("Разработчик MSS9LN"));
        var jump=new TranslateTransform();
        ((TextBlock)b.Content!).RenderTransform=jump;
        b.Click+=async (_,_) =>
        {
            var count=++taps;
            if(count%9==0) Show(owner);
            if(count%2==0 && WindowMotion.Enabled)
            {
                var bounce=new Animation
                {
                    Duration=TimeSpan.FromMilliseconds(280),Easing=new CubicEaseOut(),
                    Children={Frame(0,0),Frame(.4,-9),Frame(1,0)}
                };
                await bounce.RunAsync((TextBlock)b.Content!);
            }
        };
        return b;
    }
    private static KeyFrame Frame(double cue,double y) =>
        new() {Cue=new Cue(cue),Setters={new Setter(TranslateTransform.YProperty,y)}};

    private static void Show(Window owner)
    {
        if(open?.TryGetTarget(out var existing)==true && existing.IsVisible){existing.Activate();return;}
        var dialog=new Dialog("SITHI · MSS9LN",480,430);
        open=new(dialog);
        var mirrors=new Canvas{Width=400,Height=240,RenderTransform=new ScaleTransform(1,1)};
        foreach(var x in new[]{1,-1})
        {
            var side=new Canvas{Width=400,Height=240,RenderTransform=new ScaleTransform(x,1)};
            void Path(string data,string color)=>side.Children.Add(new Avalonia.Controls.Shapes.Path
                {Data=StreamGeometry.Parse(data),Fill=Brush(color)});
            Path("M150,20 L35,135 L68,168 L183,53 Z","#5ACAF2");
            Path("M110,108 L68,150 L140,222 L182,222 L110,150 L152,108 Z","#22B3E8");
            Path("M68,150 L110,192 L152,150 L110,108 Z","#0868B5");
            mirrors.Children.Add(side);
        }
        var name=Text("MSS9LN",22,Ink,true);
        name.HorizontalAlignment=HorizontalAlignment.Center;
        var caption=Text(T("Два отражения. Одна SITHI."),15,Muted);
        caption.HorizontalAlignment=HorizontalAlignment.Center;
        dialog.Fill(Lines("*,40,32",new Viewbox{Child=mirrors,Margin=new(12)},name,caption),dialog.Cancel("Закрыть"));
        dialog.Show(owner);
        if(!WindowMotion.Enabled)return;
        var stop=new CancellationTokenSource();
        void Refresh(){if(!WindowMotion.Enabled)stop.Cancel();}
        App.Events.Changed+=Refresh;
        dialog.Closed+=(_,_)=>{App.Events.Changed-=Refresh;stop.Cancel();};
        static KeyFrame Zoom(double cue,double scale)=>new()
        {
            Cue=new Cue(cue),Setters={new Setter(ScaleTransform.ScaleXProperty,scale),new Setter(ScaleTransform.ScaleYProperty,scale)}
        };
        var pulse=new Animation {Duration=TimeSpan.FromMilliseconds(1700),IterationCount=IterationCount.Infinite,
            Children={Zoom(0,1),Zoom(.5,1.055),Zoom(1,1)}};
        _=pulse.RunAsync(mirrors,stop.Token);
    }
}
