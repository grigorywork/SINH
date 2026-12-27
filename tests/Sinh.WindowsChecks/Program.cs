using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using Sinh.App;
using Sinh.Settings;
using MaterialDesignThemes.Wpf;
using Theme = Sinh.Settings.Theme;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var app = new Sinh.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var task = RunAsync(app);
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => app.Dispatcher.Invoke(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        try { return task.GetAwaiter().GetResult(); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { app.Shutdown(); }
    }
    internal static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T value) yield return value;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    internal static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        System.IO.Directory.CreateDirectory("artifacts/windows-ui");
        using var file = System.IO.File.Create("artifacts/windows-ui/" + name + ".png"); encoder.Save(file);
    }
    private static async Task<int> RunAsync(Sinh.App.App app)
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sinh-wpf-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        Console.WriteLine(System.Runtime.InteropServices.RuntimeInformation.OSDescription + " / " + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
        using var store = new SettingsStore(System.IO.Path.Combine(directory, "settings.json"));
        using var localization = new LocalizationService(store);
        var onBattery = false;
        using var power = new WindowsPower(() => onBattery);
        using var appearance = new AppearanceService(store, power);
        var model = new MainViewModel(store);
        var errorChanges = 0;
        var startingStatus = model.Status;
        void CountErrors(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.HasError)) errorChanges++;
        }
        model.PropertyChanged += CountErrors;
        for (var index = 0; index < 100; index++) model.ReportProgress(new("Сканирование", "fixture", index));
        Require(errorChanges == 0, "Scan progress refreshed an unchanged error state");
        model.SetError(new System.IO.IOException("test fixture"));
        Require(model.CopyError.CanExecute(null), "A real error did not enable the diagnostic action");
        model.SetStatus(startingStatus);
        Require(errorChanges == 2 && !model.CopyError.CanExecute(null), "Clearing a real error lost the diagnostic state change");
        model.PropertyChanged -= CountErrors;
        Console.WriteLine("PASS 100 progress reports avoid error refresh while errors still update their controls");
        var window = new MainWindow(model); app.MainWindow = window;
        window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(window.IsLoaded && window.IsVisible, "MainWindow did not load");
        var mark = (Image)window.Template.FindName("BrandIcon", window);
        Require(window.Icon is BitmapFrame { PixelWidth: 256 } && ReferenceEquals(mark.Source, window.Icon), "The title and window must use the shared SITHI icon");
        Require(window.FindResource("MaterialDesignOutlinedButton") is Style, "Material Design resources missing");
        Capture(window, "window-frame");
        Require(window.UseLayoutRounding, "Window layout rounding missing");
        Require(TextOptions.GetTextRenderingMode(window) == TextRenderingMode.Grayscale,
            $"Text rendering mode is {TextOptions.GetTextRenderingMode(window)}");
        Require(System.Windows.Shell.WindowChrome.GetWindowChrome(window) != null, "Title bar chrome missing");
        var settingsButton = (Button)window.Template.FindName("SettingsButton", window);
        var closeButton = (Button)window.Template.FindName("Close", window);
        Require(settingsButton.IsVisible && ReferenceEquals(settingsButton.Command, model.Settings) &&
            System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(settingsButton),
            $"Settings title action: {settingsButton.Visibility} command={settingsButton.Command} hit={System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(settingsButton)}");
        Require(closeButton.IsVisible && System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(closeButton),
            "Close action is unavailable");
        Require(store.Current.Appearance is { Theme: Theme.Dark, Accent: "Theme", Font: "builtin:open_sans" },
            "New profiles did not receive the SITHI palette and font");
        Console.WriteLine("PASS SITHI window frame, title actions, text rendering and new profile style");
        Console.WriteLine("PASS WPF main XAML, icon and Material Design runtime resources");
        Require(TransitionAssist.GetDisableTransitions(window) == !WindowMotion.Enabled && RippleAssist.GetIsDisabled(window) == !WindowMotion.Enabled, "Reduced-motion policy did not reach Material Design controls");
        await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Glass = true } });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var animatedList = (UIElement)window.FindName("PairsFrame");
        if (WindowMotion.Enabled)
        {
            WindowMotion.Reveal(animatedList, 5000);
            Require(DependencyPropertyHelper.GetValueSource(animatedList, UIElement.OpacityProperty).IsAnimated, "The child reveal did not animate");
        }
        onBattery = true; power.Refresh();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!WindowMotion.Enabled && TransitionAssist.GetDisableTransitions(window) &&
            RippleAssist.GetIsDisabled(window) && ReferenceEquals(window.Background, app.Resources["Surface"]) &&
            store.Current.Appearance.Glass && !DependencyPropertyHelper.GetValueSource(animatedList, UIElement.OpacityProperty).IsAnimated,
            "Power-saving policy did not disable active child motion and glass without losing preferences");
        onBattery = false; power.Refresh();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!WindowMotion.ConserveEnergy && ReferenceEquals(window.Background, app.Resources["Surface"]) == SystemParameters.HighContrast,
            "AC power did not restore the configured appearance");
        await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Glass = false } });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Console.WriteLine("PASS WPF battery appearance and restoration on AC");
        Capture(window, "main-ru");
        var settings = new SettingsWindow(store) { Owner = window }; settings.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        foreach (var expander in Children<Expander>(settings).ToArray()) expander.IsExpanded = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(Children<Expander>(settings).All(e => e.Content != null), "Lazy settings panel failed");
        var expandedSection = Children<Expander>(settings).First();
        var sectionContent = (UIElement)expandedSection.Content;
        if (WindowMotion.Enabled)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (DependencyPropertyHelper.GetValueSource(sectionContent, UIElement.OpacityProperty).IsAnimated)
                await Task.Delay(20, timeout.Token);
        }
        expandedSection.IsExpanded = false;
        expandedSection.IsExpanded = true;
        Require(ReferenceEquals(sectionContent, expandedSection.Content) &&
            !DependencyPropertyHelper.GetValueSource(sectionContent, UIElement.OpacityProperty).IsAnimated,
            "Reopening an existing settings section rebuilt its content or restarted a reveal");
        Require(Children<Expander>(settings).Count() == 5, "Settings contain redundant sections");
        Require(ReferenceEquals(settings.Icon, window.Icon) && Children<Image>(settings).Any(image => ReferenceEquals(image.Source, window.Icon)),
            "The settings window and About panel must use the shared SITHI icon");
        Require(!Children<TextBlock>(settings).Any(t => t.Text.Contains("NoteLS")) && !Children<RadioButton>(settings).Any(b => b.GroupName == "Icons"), "Removed branding or icon picker remains");
        Console.WriteLine("PASS five lazy settings sections without legacy icon picker or branding");
        Capture(settings, "settings-ru");
        GC.Collect(); GC.WaitForPendingFinalizers();
        foreach (var theme in new[] { Theme.Dark, Theme.Light, Theme.Dark })
        {
            await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = theme } });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var color = ((SolidColorBrush)app.Resources["Surface"]).Color;
            Require(theme == Theme.Dark ? color.R < 80 : color.R > 180, "Theme observer lost after GC");
        }
        settings.Close();
        var recreated = new SettingsWindow(store) { Owner = window }; recreated.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); recreated.Close();
        Console.WriteLine("PASS theme updates after GC and settings-window recreation");
        foreach (var scale in new[] { .85, 1d, 1.15 })
        {
            await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Scale = scale } }); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(Math.Abs((double)app.Resources["AppFontSize"] - 14 * scale) < .01, "Font scale resource did not update");
        }
        var original = store.Current.Appearance;
        var glass = new GlassWindow(original) { Owner = window }; glass.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Children<Slider>(glass).First().Value = 17; glass.Close();
        Require(glass.Result == null && store.Current.Appearance == original, "Closing glass draft saved settings");
        var surfaceBeforeLanguage = app.Resources["Surface"];
        await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Language = "en" } }); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(ReferenceEquals(surfaceBeforeLanguage, app.Resources["Surface"]), "Changing language rebuilt the visual palette");
        Require(((FrameworkElement)window.FindName("Welcome")).IsVisible && !animatedList.IsVisible,
            "An empty profile did not show the first-run panel");
        Require(Children<Button>((DependencyObject)window.FindName("Welcome")).Single().Command == model.Add,
            "First-run action does not open the pair editor");
        await store.UpdateAsync(s => s with { Pairs = [new FolderPair { Paused = true, Source = directory, Destination = directory + "-unused" }] });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!((FrameworkElement)window.FindName("Welcome")).IsVisible && animatedList.IsVisible,
            "A paused pair was confused with an empty list");
        var compare = Children<Button>(window).Single(b => AutomationProperties.GetName(b) == "Compare");
        Require(compare.Content is PackIcon { Kind: PackIconKind.Compare } && compare.ToolTip?.ToString() == "Compare" &&
            new ButtonAutomationPeer(compare).GetName() == "Compare" && compare.Focusable && compare.MinHeight >= 40 && compare.MinWidth >= 40,
            "Compare icon lost its translated tooltip, accessible name, focus or hit area");
        var synchronize = (Button)window.FindName("SyncAction");
        Require(Children<PackIcon>(synchronize).Any(i => i.Kind == PackIconKind.Sync) &&
            new ButtonAutomationPeer(synchronize).GetName() == "Sync selected (0)", "Sync icon lost its accessible selection count");
        Capture(window, "main-en-dark");
        Console.WriteLine("PASS interface font scales, discarded glass draft and English captions");
        var viewport = (ScrollViewer)window.FindName("LayoutViewport");
        var pairsList = (ListBox)window.FindName("PairsList");
        window.MinHeight = 300; window.Height = 420;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout();
        viewport.ScrollToEnd(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(pairsList.ActualHeight >= 150 && !double.IsInfinity(pairsList.Height) && VirtualizingPanel.GetIsVirtualizing(pairsList), "Small window lost its bounded virtualized list");
        var footer = Children<DeveloperSignature>(window).First();
        var footerBounds = footer.TransformToAncestor(viewport).TransformBounds(new Rect(footer.RenderSize));
        Require(footerBounds.Bottom <= viewport.ActualHeight + 2, "Bottom actions cannot be scrolled into view");
        Capture(window, "main-small-large-font");
        window.Height = 740; window.MinHeight = 500; viewport.ScrollToHome();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Console.WriteLine("PASS small-window scrolling and finite virtualized list viewport");
        using (var cancelDialog = new CancellationTokenSource())
        {
            var dialog = new Window { Title = "Cancellation check", Width = 300, Height = 180 };
            _ = app.Dispatcher.InvokeAsync(cancelDialog.Cancel, DispatcherPriority.ContextIdle);
            Require(CancelableDialog.Show(dialog, window, cancelDialog.Token) != true && !dialog.IsVisible, "Cancellation left a modal approval window open");
        }
        Console.WriteLine("PASS cancellation closes a modal approval window");
        foreach (var font in FontCatalog.BuiltIns)
        {
            var family = FontCatalog.Resolve("builtin:" + font.Id);
            Require(family.GetTypefaces().Any(t => t.TryGetGlyphTypeface(out var glyph) && glyph.CharacterToGlyphMap.ContainsKey('Я') && glyph.CharacterToGlyphMap.ContainsKey('A')), "Embedded font lacks Cyrillic/Latin: " + font.Name);
        }
        Console.WriteLine("PASS ten embedded font families contain Cyrillic and Latin glyphs");
        await ViewChecks.RunAsync(store, model, window, directory);
        await SelectionChecks.RunAsync(store, model, window, directory);
        await FailureChecks.RunAsync(model, directory);
        await HistoryChecks.RunAsync(store, window, directory);
        await PresentationChecks.RunAsync(store, model, window, directory);
        await BackgroundChecks.RunAsync(directory);
        await ManualPlanChecks.RunAsync(directory);
        var signature = Children<DeveloperSignature>(window).First();
        var button = Children<Button>(signature).First();
        Require(DeveloperSignature.Developer == "MSS9LN" && button.MinHeight >= 40, "Developer identity or hit area changed");
        for (var count = 1; count <= 8; count++)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!app.Windows.OfType<EasterEggWindow>().Any(w => w.IsVisible), "Easter egg opened before ninth activation");
            if (count == 2 && WindowMotion.Enabled)
            {
                await Task.Delay(90);
                var text = (TextBlock)button.Content;
                Require(((TranslateTransform)text.RenderTransform).Y < 0, "Second activation did not bounce");
                await Task.Delay(250);
            }
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var egg = app.Windows.OfType<EasterEggWindow>().Single(w => w.IsVisible);
        Require(egg.Owner == window && egg.Title.Contains("MSS9LN"), "Ninth-activation easter egg identity/owner incorrect");
        var source = PresentationSource.FromVisual(egg)!;
        egg.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Require(!egg.IsVisible, "Escape did not close easter egg");
        Console.WriteLine("PASS MSS9LN activation counts, bounce policy, ninth activation and Escape");
        window.Close(); await store.FlushAsync();
        System.IO.Directory.Delete(directory, true);
        return 0;
    }
}
