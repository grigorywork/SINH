using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MaterialDesignThemes.Wpf;

namespace Sinh.App;

public sealed class PairActionsButton : Button
{
    public PairActionsButton()
    {
        Content = new PackIcon { Kind = PackIconKind.DotsHorizontal, Width = 22, Height = 22 };
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (DataContext is not PairViewModel row || Window.GetWindow(this) is not MainWindow owner) return;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = this };
        owner.AddPairActions(menu, row);
        menu.Closed += (_, _) => { if (ContextMenu == menu) ContextMenu = null; };
        ContextMenu = menu;
        menu.IsOpen = true;
    }
}
