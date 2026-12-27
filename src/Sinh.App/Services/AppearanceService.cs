using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Sinh.Settings;
using MaterialDesignThemes.Wpf;
using Theme = Sinh.Settings.Theme;

namespace Sinh.App;

internal sealed class AppearanceService : IDisposable
{
    private static WeakReference<AppearanceService>? active;
    private readonly SettingsStore store;
    private readonly WindowsPower? power;
    private Appearance? applied;
    private bool appliedDark;
    private Color appliedAccent;
    private bool appliedHighContrast;
    private bool appliedConserve;
    private bool appliedMotion;
    private Color appliedSurface;
    private int applyQueued;
    private volatile bool disposed;

    static AppearanceService() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(WindowLoaded));
    public AppearanceService(SettingsStore store, WindowsPower? power = null)
    {
        this.store = store;
        this.power = power;
        active = new(this);
        store.Changed += Changed;
        if (power != null) power.Changed += PowerChanged;
        SystemEvents.UserPreferenceChanged += SystemChanged;
        SystemParameters.StaticPropertyChanged += MotionChanged;
        Apply();
    }
    private static void WindowLoaded(object sender, RoutedEventArgs e)
    {
        if (active == null || !active.TryGetTarget(out var service)) return;
        var window = (Window)sender;
        // WPF implicit styles do not flow from Window to derived MainWindow/SettingsWindow types.
        if (window.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            window.SetResourceReference(FrameworkElement.StyleProperty, typeof(Window));
        if (!(bool)window.GetValue(DpiHookedProperty))
        {
            window.SetValue(DpiHookedProperty, true);
            window.DpiChanged += (_, _) => window.Dispatcher.InvokeAsync(() => NativeAppearance.FitInitialWindow(window));
        }
        if (service.applied is { } appearance)
            NativeAppearance.Apply(window, appearance, service.appliedDark, service.appliedSurface, service.appliedConserve);
        NativeAppearance.FitInitialWindow(window);
        WindowMotion.Apply(window);
    }
    private static readonly DependencyProperty DpiHookedProperty = DependencyProperty.RegisterAttached("DpiHooked", typeof(bool), typeof(AppearanceService), new PropertyMetadata(false));
    private void Changed(object? sender, AppSettings settings)
    {
        if (Volatile.Read(ref applied) != settings.Appearance)
            RequestApply();
    }
    private static bool SameVisualAppearance(Appearance? previous, Appearance current) =>
        previous == current || (previous != null && previous.Language != current.Language &&
            previous == (current with { Language = previous.Language }));
    private void SystemChanged(object sender, UserPreferenceChangedEventArgs e) => RequestApply();
    private void PowerChanged() => RequestApply();
    private void MotionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            RequestApply();
    }
    private void RequestApply()
    {
        if (disposed || Interlocked.Exchange(ref applyQueued, 1) != 0) return;
        System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            Volatile.Write(ref applyQueued, 0);
            if (!disposed) Apply();
        });
    }
    private bool IsDark(Appearance a) => a.Theme == Theme.System
        ? Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0
        : a.Theme is Theme.Dark or Theme.Graphite;
    private void Apply()
    {
        var app = System.Windows.Application.Current;
        var a = store.Current.Appearance;
        var dark = IsDark(a);
        var conserve = power?.Conserve == true;
        var highContrast = SystemParameters.HighContrast;
        var accent = a.Accent switch
        {
            "Theme" when a.Theme == Theme.Graphite => ColorOf("#66DBCB"),
            "Theme" when a.Theme == Theme.WarmLight => ColorOf("#087977"),
            "Theme" => ColorOf(dark ? "#67D9FF" : "#006782"),
            "Purple" => ColorOf("#8271E8"),
            "Blue" => ColorOf("#4584E5"),
            "Green" => ColorOf("#39966F"),
            "Orange" => ColorOf("#D38638"),
            "Pink" => ColorOf("#CC6B9C"),
            "Teal" => ColorOf("#299FAD"),
            _ => SystemParameters.WindowGlassColor
        };
        if (highContrast) accent = SystemColors.HighlightColor;
        WindowMotion.ConserveEnergy = conserve;
        var motion = WindowMotion.Enabled;
        if (SameVisualAppearance(applied, a) &&
            appliedDark == dark && appliedAccent == accent && appliedHighContrast == highContrast && appliedConserve == conserve)
        {
            Volatile.Write(ref applied, a);
            if (appliedMotion != motion)
            {
                appliedMotion = motion;
                foreach (Window window in app.Windows) WindowMotion.ApplyPolicy(window);
            }
            return;
        }
        var (background, panel, ink, muted, line, selection) = a.Theme switch
        {
            Theme.Graphite => ("#1E2429", "#252C33", "#F2F5F5", "#AFBAC3", "#52616B", "#303D42"),
            Theme.WarmLight => ("#F6F3EB", "#FFFEFB", "#242B30", "#585D5C", "#A19C92", "#E2F2ED"),
            _ when dark => ("#181B27", "#222635", "#F2F5FC", "#B6BFD3", "#434D63", "#293346"),
            _ => ("#F5F6FA", "#FFFFFF", "#202235", "#62667D", "#DDE0EA", "#EBEEF7")
        };
        var surface = highContrast ? SystemColors.WindowColor : ColorOf(background);
        app.Resources["Surface"] = Frozen(new SolidColorBrush(surface));
        app.Resources["Panel"] = highContrast ? SystemColors.WindowBrush : Brush(panel);
        app.Resources["Ink"] = highContrast ? SystemColors.WindowTextBrush : Brush(ink);
        app.Resources["Muted"] = highContrast ? SystemColors.WindowTextBrush : Brush(muted);
        app.Resources["Line"] = highContrast ? SystemColors.WindowTextBrush : Brush(line);
        app.Resources["SelectionSurface"] = highContrast ? SystemColors.WindowBrush : Brush(selection);
        app.Resources["Accent"] = Frozen(new SolidColorBrush(accent));
        app.Resources["WarningInk"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#FFCA79" : "#834100");
        app.Resources["SuccessInk"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#76E3C0" : "#075E47");
        app.Resources["ActionFill"] = highContrast ? SystemColors.HighlightBrush : Brush(dark ? "#57DDFC" : "#006782");
        app.Resources["ActionInk"] = highContrast ? SystemColors.HighlightTextBrush : Brush(dark ? "#071D2B" : "#FFFFFF");
        app.Resources["FocusOutline"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#AC92FF" : "#274874");
        void Tone(string name, string light, string night, Brush contrast) =>
            app.Resources[name] = highContrast ? contrast : Brush(dark ? night : light);
        Tone("ControlLine", "#7A889F", "#59677C", SystemColors.WindowTextBrush);
        Tone("ActionLine", "#35809A", "#438BAD", SystemColors.WindowTextBrush);
        Tone("ActionText", "#006782", "#76DFFF", SystemColors.WindowTextBrush);
        Tone("BadgeFill", "#D7F1FF", "#213E53", SystemColors.WindowBrush);
        Tone("SuccessFill", "#DCF5EC", "#153734", SystemColors.WindowBrush);
        Tone("DangerFill", "#FFF4E4", "#342B25", SystemColors.WindowBrush);
        Tone("DangerLine", "#A36208", "#BC8B4E", SystemColors.WindowTextBrush);
        Tone("FieldFill", "#F8FAFE", "#1A1E2B", SystemColors.WindowBrush);
        if (!highContrast && a.Theme is Theme.WarmLight or Theme.Graphite)
        {
            app.Resources["FieldFill"] = app.Resources["Surface"];
            app.Resources["BadgeFill"] = app.Resources["SelectionSurface"];
            app.Resources["ActionText"] = Brush(dark ? "#76E5CF" : "#087977");
            app.Resources["ActionLine"] = Brush(dark ? "#448B83" : "#478773");
        }
        app.Resources["AppFontFamily"] = FontCatalog.Resolve(a.Font);
        app.Resources["AppFontSize"] = 14 * a.Scale;
        app.Resources["LabelFontSize"] = 15 * a.Scale;
        app.Resources["BodyFontSize"] = 16 * a.Scale;
        app.Resources["TitleFontSize"] = 20 * a.Scale;
        app.Resources["SectionFontSize"] = 22 * a.Scale;
        app.Resources["RowTitleFontSize"] = 18 * a.Scale;
        app.Resources["DialogTitleFontSize"] = 27 * a.Scale;
        app.Resources["DeveloperHeroFontSize"] = 28 * a.Scale;
        if (applied == null)
            app.Resources["AppIcon"] = BitmapDecoder.Create(AssetUris.AppIcon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[^1];
        if (a.Glass && !conserve && !highContrast)
        {
            var tint = Tint(a, dark);
            var density = Math.Clamp((100 - a.Transparency) / 100 * .65 + a.Frost / 100 * .2, 0, .9);
            var mixed = Color.FromRgb((byte)(surface.R * (1 - density) + tint.R * density), (byte)(surface.G * (1 - density) + tint.G * density), (byte)(surface.B * (1 - density) + tint.B * density));
            app.Resources["WindowSurface"] = CreatePattern(a.Background, surface, mixed);
            var alpha = (byte)Math.Clamp(255 * (100 - a.Transparency) / 100 + a.Frost * .35, 0, 255);
            app.Resources["GlassSurface"] = CreatePattern(a.Background, Color.FromArgb((byte)(alpha / 2), surface.R, surface.G, surface.B), Color.FromArgb(alpha, tint.R, tint.G, tint.B));
        }
        else
        {
            app.Resources["WindowSurface"] = app.Resources["Surface"];
            app.Resources["GlassSurface"] = app.Resources["Surface"];
        }
        var palette = new PaletteHelper();
        var theme = palette.GetTheme();
        theme.SetBaseTheme(dark ? BaseTheme.Dark : BaseTheme.Light);
        theme.SetPrimaryColor(accent);
        palette.SetTheme(theme);
        Volatile.Write(ref applied, a);
        appliedDark = dark;
        appliedAccent = accent;
        appliedHighContrast = highContrast;
        appliedConserve = conserve;
        appliedMotion = motion;
        appliedSurface = surface;
        foreach (Window window in app.Windows)
        {
            NativeAppearance.Apply(window, a, dark, surface, conserve);
            WindowMotion.ApplyPolicy(window);
        }
    }
    private static Color Tint(Appearance a, bool dark) => ColorOf(a.Tint switch
    {
        "Blue" => "#729AD4",
        "Teal" => "#69BFBD",
        "Lilac" => "#B79BDE",
        "Pink" => "#DEA9CC",
        "Amber" => "#DCBE81",
        "Green" => "#8EC2A0",
        "Graphite" => "#7D8593",
        _ => dark ? "#34334B" : "#E5E4F3"
    });
    internal static Brush CreatePattern(string pattern, Color background, Color tint)
    {
        if (pattern == "Solid") return Frozen(new SolidColorBrush(tint));
        if (pattern == "Stripes")
        {
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(background), null, new RectangleGeometry(new Rect(0, 0, 64, 64))));
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(tint), null, Geometry.Parse("M0,0 L32,0 L64,32 L64,64 Z M0,32 L32,64 L0,64 Z")));
            return Frozen(new DrawingBrush(drawing) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 64, 64), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None });
        }
        return Frozen(new LinearGradientBrush(new GradientStopCollection { new(tint, 0), new(background, .55), new(tint, 1) }, 35));
    }
    private static Color ColorOf(string value) => (Color)ColorConverter.ConvertFromString(value);
    private static SolidColorBrush Brush(string value) => Frozen(new SolidColorBrush(ColorOf(value)));
    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
    public void Dispose()
    {
        disposed = true;
        store.Changed -= Changed;
        if (power != null) power.Changed -= PowerChanged;
        SystemEvents.UserPreferenceChanged -= SystemChanged;
        SystemParameters.StaticPropertyChanged -= MotionChanged;
        if (active?.TryGetTarget(out var service) == true && ReferenceEquals(service, this))
        {
            active = null;
            WindowMotion.ConserveEnergy = false;
        }
    }
}
