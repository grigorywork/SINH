using System.Windows;
using System.Windows.Media.Animation;
using MaterialDesignThemes.Wpf;

namespace Sinh.App;

internal static class WindowMotion
{
    internal static bool ConserveEnergy { get; set; }
    internal static bool Enabled => !ConserveEnergy && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    private static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached("Shown", typeof(bool), typeof(WindowMotion), new PropertyMetadata(false));
    private static readonly Dictionary<UIElement, DoubleAnimation> reveals = [];

    internal static void Apply(Window window)
    {
        ApplyPolicy(window);
        if ((bool)window.GetValue(ShownProperty)) return;
        window.SetValue(ShownProperty, true);
        if (window.Content is UIElement content) Reveal(content, 165);
    }

    internal static void ApplyPolicy(Window window)
    {
        var enabled = Enabled;
        TransitionAssist.SetDisableTransitions(window, !enabled);
        RippleAssist.SetIsDisabled(window, !enabled);
        if (!enabled && reveals.Count > 0)
        {
            foreach (var element in reveals.Keys.ToArray())
                element.BeginAnimation(UIElement.OpacityProperty, null);
            reveals.Clear();
        }
        if (window is EasterEggWindow egg) egg.RefreshMotion();
        if (window.DataContext is MainViewModel model) model.RefreshMotion();
    }

    // Only animate actual page changes, never individual rows or background status ticks.
    internal static void PageVisible(object sender, DependencyPropertyChangedEventArgs change)
    {
        if (change.NewValue is true && sender is FrameworkElement { IsLoaded: true } page)
            Reveal(page);
    }

    internal static void Reveal(UIElement element, int milliseconds = 140)
    {
        if (!Enabled) return;
        var opacity = (double)element.GetAnimationBaseValue(UIElement.OpacityProperty);
        var animation = new DoubleAnimation(opacity * .68, opacity, TimeSpan.FromMilliseconds(milliseconds))
        { FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        animation.Completed += (_, _) =>
        {
            if (!ReferenceEquals(reveals.GetValueOrDefault(element), animation)) return;
            reveals.Remove(element);
            element.BeginAnimation(UIElement.OpacityProperty, null);
        };
        reveals[element] = animation;
        element.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }
}
