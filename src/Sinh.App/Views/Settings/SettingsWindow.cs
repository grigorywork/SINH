using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sinh.Settings;
using PackIconKind = MaterialDesignThemes.Wpf.PackIconKind;

namespace Sinh.App;

public sealed partial class SettingsWindow : SithiWindow
{
    private readonly SettingsStore store;
    private readonly Func<bool> profileChangesAllowed;
    private readonly Func<Guid?> getSystemVolumeId;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    public SettingsWindow(SettingsStore store, Func<bool>? profileChangesAllowed = null)
        : this(store, profileChangesAllowed, WindowsVolumes.SystemVolumeId) { }

    internal SettingsWindow(SettingsStore store, Func<bool>? profileChangesAllowed, Func<Guid?> getSystemVolumeId)
    {
        this.profileChangesAllowed = profileChangesAllowed ?? (() => true);
        this.getSystemVolumeId = getSystemVolumeId;
        this.store = store; Title = "SITHI — настройки"; Width = 720; Height = 640; MinWidth = 520; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var layout = new DockPanel();
        Content = layout;
        var stack = new StackPanel { Margin = new Thickness(24, 20, 24, 0) };
        var viewport = new ScrollViewer
        {
            Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        void Section(string title, PackIconKind glyph, Func<UIElement> build)
        {
            var expander = new Expander { Header = title, Tag = glyph };
            expander.SetResourceReference(StyleProperty, "SettingsSection");
            expander.Expanded += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, expander)) return;
                if (expander.Content == null)
                {
                    var content = build();
                    expander.Content = content;
                    Localizer.Attach(content);
                    WindowMotion.Reveal(content);
                }
                if (title == "Пары папок")
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (expander.IsExpanded && expander.IsVisible && expander.Content is FrameworkElement panel)
                        {
                            if (expander.ActualHeight <= viewport.ActualHeight) expander.BringIntoView();
                            else panel.BringIntoView();
                        }
                    }, System.Windows.Threading.DispatcherPriority.Loaded);
            };
            stack.Children.Add(expander);
        }
        Section("Внешний вид", PackIconKind.PaletteOutline, AppearancePanel);
        Section("Пары папок", PackIconKind.FolderMultipleOutline, PairsPanel);
        Section("История и восстановление", PackIconKind.History, HistoryPanel);
        Section("Дополнительно", PackIconKind.Tune, () =>
        {
            var panel = new StackPanel();
            var showPlan = new CheckBox { Content = "Показывать план при ручной синхронизации", IsChecked = store.Current.ShowPlanBeforeSync, MinHeight = 40 };
            showPlan.Checked += (_, _) => Save(s => s with { ShowPlanBeforeSync = true });
            showPlan.Unchecked += (_, _) => Save(s => s with { ShowPlanBeforeSync = false });
            panel.Children.Add(showPlan);
            panel.Children.Add(StartupPanel()); panel.Children.Add(PerformancePanel());
            panel.Children.Add(Text("Копия настроек")); panel.Children.Add(ConfigurationPanel());
            return panel;
        });
        Section("О программе", PackIconKind.InformationOutline, () =>
        {
            var about = new StackPanel();
            var identity = new DockPanel();
            var mark = new Image { Width = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0) };
            mark.SetResourceReference(Image.SourceProperty, "AppIcon");
            identity.Children.Add(mark);
            var description = Text(""); description.SetBinding(TextBlock.TextProperty, Localizer.FormattedTranslation("About", App.DisplayVersion));
            identity.Children.Add(description);
            about.Children.Add(identity);
            about.Children.Add(new DeveloperSignature { HorizontalAlignment = HorizontalAlignment.Left });
            return about;
        });
        stack.Children.Add(status);
        var close = ActionContent.Button("Готово", MaterialDesignThemes.Wpf.PackIconKind.Check, true);
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(24, 8, 24, 16);
        close.Click += (_, _) => { if (IsVisible) Close(); };
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(viewport);
        Closing += async (_, e) =>
        {
            if (!store.HasPendingSaves) return;
            e.Cancel = true; IsEnabled = false;
            try { await store.FlushAsync(); IsEnabled = true; Close(); }
            catch (Exception ex) { IsEnabled = true; status.Text = ex.Message; }
        };
    }
    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8) };
    private async void Save(Func<AppSettings, AppSettings> update)
    {
        try { await store.UpdateAsync(update); status.Text = "Сохранено"; }
        catch (Exception ex) { status.Text = "Не удалось сохранить: " + ex.Message; }
    }
}
