using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using Sinh.Settings;

namespace Sinh.App;

internal sealed partial class Localizer : INotifyPropertyChanged
{
    internal static Binding Translation(string key) => new(nameof(Language)) { Source = Current, Mode = BindingMode.OneWay, Converter = TranslationConverter.Instance, ConverterParameter = key };
    private sealed record FormatKey(string Key, object?[] Args);
    internal static Binding FormattedTranslation(string key, params object?[] args) => new(nameof(Language)) { Source = Current, Converter = FormatConverter.Instance, ConverterParameter = new FormatKey(key, args) };
    private sealed class FormatConverter : IValueConverter
    {
        internal static readonly FormatConverter Instance = new();
        public object Convert(object value, Type type, object parameter, CultureInfo culture) { var key = (FormatKey)parameter; return Format(key.Key, key.Args.ToArray()); }
        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
    internal static MultiBinding CaptionBinding(string path) => new() { Converter = CaptionMultiConverter.Instance, Bindings = { new Binding(nameof(Language)) { Source = Current }, new Binding(path) } };
    private sealed class CaptionMultiConverter : IMultiValueConverter
    {
        internal static readonly CaptionMultiConverter Instance = new();
        public object Convert(object[] values, Type type, object parameter, CultureInfo culture) => T(values.Length > 1 ? values[1]?.ToString() ?? "" : "");
        public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) => types.Select(_ => Binding.DoNothing).ToArray();
    }
    internal static IValueConverter CaptionConverter { get; } = new CaptionTranslationConverter();
    private sealed class CaptionTranslationConverter : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, CultureInfo culture) => T(value?.ToString() ?? "");
        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
    internal static void Attach(DependencyObject parent)
    {
        void Label(DependencyObject target, DependencyProperty property)
        {
            if (!BindingOperations.IsDataBound(target, property) && target.GetValue(property) is string value && English.ContainsKey(value)) BindingOperations.SetBinding(target, property, Translation(value));
        }
        // Only whitelisted app captions are bound. User inputs and existing data bindings are untouched.
        if (parent is Window) Label(parent, Window.TitleProperty);
        if (parent is TextBlock) Label(parent, TextBlock.TextProperty);
        if (parent is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Label) Label(parent, ContentControl.ContentProperty);
        if (parent is HeaderedContentControl) Label(parent, HeaderedContentControl.HeaderProperty);
        if (parent is FrameworkElement) Label(parent, FrameworkElement.ToolTipProperty);
        if (parent is DataGrid table) foreach (var column in table.Columns) Label(column, DataGridColumn.HeaderProperty);
        Label(parent, System.Windows.Automation.AutomationProperties.NameProperty);
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()) Attach(child);
    }
    private sealed class TranslationConverter : IValueConverter
    {
        internal static readonly TranslationConverter Instance = new();
        public object Convert(object value, Type type, object parameter, CultureInfo culture) => T((string)parameter);
        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider provider) => Localizer.Translation(key).ProvideValue(provider);
}

internal sealed class LocalizationService : IDisposable
{
    private readonly SettingsStore store;
    static LocalizationService() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) => Localizer.Attach((Window)sender)));
    internal LocalizationService(SettingsStore store) { this.store = store; Localizer.Current.Language = store.Current.Appearance.Language; store.Changed += Changed; }
    private void Changed(object? sender, AppSettings settings)
    {
        if (Localizer.Current.Language != settings.Appearance.Language)
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() => Localizer.Current.Language = store.Current.Appearance.Language);
    }
    public void Dispose() => store.Changed -= Changed;
}
