using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using Sinh.Settings;

namespace Sinh.App;

internal sealed class Localizer : INotifyPropertyChanged
{
    private static readonly Dictionary<string, string> English = LoadEnglish();
    private static readonly string[] RussianFileUnits = ["Б", "КиБ", "МиБ", "ГиБ", "ТиБ"];
    private static readonly string[] EnglishFileUnits = ["B", "KiB", "MiB", "GiB", "TiB"];
    internal static Localizer Current { get; } = new();
    private string language = "";
    public string Language
    {
        get => Volatile.Read(ref language);
        internal set
        {
            var next = value == "en" ? "en" : "ru";
            if (language == next) return;
            Volatile.Write(ref language, next);
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(next == "en" ? "en-US" : "ru-RU");
            PropertyChanged?.Invoke(this, new(nameof(Language)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    internal static string T(string russian) => Current.Language == "en" && English.TryGetValue(russian, out var english) ? english : russian;
    internal static string FileSize(long bytes)
    {
        var units = Current.Language == "en" ? EnglishFileUnits : RussianFileUnits;
        var unit = 0;
        var size = (double)bytes;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return size.ToString(unit == 0 ? "N0" : "0.##") + " " + units[unit];
    }
    internal static string Error(Exception error)
    {
        var message = error.Message;
        if (English.ContainsKey(message)) return T(message);
        var colon = message.IndexOf(": ", StringComparison.Ordinal);
        return colon >= 0 ? T(message[..colon]) + message[colon..] : message;
    }
    internal static string Format(string key, params object?[] args)
    {
        var english = Current.Language == "en";
        var format = key switch
        {
            "ChangeCount" => english ? "Changes: {0}" : "Изменений: {0}",
            "GroupIncluded" => english ? "Selected {0}/{1}" : "Выбрано {0}/{1}",
            "GroupErrors" => english ? "Errors: {0}" : "Ошибок: {0}",
            "RemoveProfile" => english ? "Remove “{0}” from the list? Files will be kept.\n{1}\n→ {2}" : "Удалить «{0}» из списка? Файлы сохранятся.\n{1}\n→ {2}",
            "SyncSelection" => english ? "Sync selected ({0})" : "Синхронизировать ({0})",
            "TrayWriting" => english ? "SITHI writing · {0} files · {1} waiting pairs" : "Запись SITHI · файлов {0} · пар в очереди {1}",
            "TrayQueue" => english ? "SITHI working · {0} waiting pairs" : "SITHI работает · пар в очереди {0}",
            "SyncCompleted" => english ? "Synchronization completed · {0} operations." : "Синхронизация завершена · {0} операций.",
            "SynchronizedPairs" => english ? "Profiles synchronized: {0}" : "Синхронизировано пар: {0}",
            "BulkUsbEnabled" => english ? "USB connection sync enabled. Profiles changed — {0}." : "Запуск при подключении USB включён. Обновлено пар — {0}.",
            "BulkUsbDisabled" => english ? "USB connection sync disabled. Profiles changed — {0}." : "Запуск при подключении USB выключен. Обновлено пар — {0}.",
            "BulkUsbUnavailable" => english ? "Profiles needing a USB binding — {0}. Check the device selected in each profile." : "Пар без подтверждённой привязки USB — {0}. Проверьте носитель в настройках пары.",
            "StagePath" => "{0} · {1}",
            "PairOperations" => english ? "{0} · operations: {1}" : "{0} · операций: {1}",
            "ProgressBytes" => english ? "{0:N1} / {1:N1} MiB" : "{0:N1} / {1:N1} МиБ",
            "ProgressScan" => english ? "Read: {0:N1} MiB" : "Прочитано: {0:N1} МиБ",
            "ProgressOperations" => english ? "{0:N0} / {1:N0} operations" : "{0:N0} / {1:N0} операций",
            "PlanSpace" => english ? "{0} · free {1} · temporary space {2} · estimated remaining {3}" : "{0} · свободно {1} · временно нужно {2} · останется примерно {3}",
            "PlanSpaceUnknown" => english ? "{0} · temporarily needed {1} · free space unavailable" : "{0} · временно нужно {1} · свободное место неизвестно",
            "ConfirmPlanDeletions" => english ? "Items to be deleted · {0}. Check the destination root for each deletion." : "Объектов к удалению · {0}. Проверьте корень назначения для каждого удаления.",
            "MirrorHistoryIntro" => english ? "“{0}” · saved versions from the mirror run at {1}" : "«{0}» · версии из запуска зеркала {1}",
            "EjectVeto" => english ? "Windows denied device removal: {0}" : "Windows отклонила извлечение: {0}",
            "PlanSummary" => english ? "Operations: {0} · Deletions: {1} · Copy: {2} · Conflicts: {3}\nSource ({6}): {4}\nDestination ({7}): {5}" : "Операций: {0} · Удалений: {1} · Копирование: {2} · Конфликтов: {3}\nИсточник ({6}): {4}\nНазначение ({7}): {5}",
            "ImportSummary" => english ? "Replace settings? Profiles: {0}; unavailable or invalid paths: {1}. All profiles will be paused; automatic runs and deletions disabled. Current settings will be backed up." : "Заменить настройки? Пар: {0}; недоступных или недопустимых путей: {1}. Все пары будут на паузе; автоматика и удаления выключены. Текущие настройки сохранятся отдельной копией.",
            "About" => "SITHI {0}",
            "HistoryIntro" => english ? "File history for “{0}” · stored on this computer" : "История файлов пары «{0}» · хранится на этом компьютере",
            "HistoryUsage" => english ? "All history · {0} of {1}" : "Вся история · {0} из {1}",
            "HistoryNearLimit" => english ? "History is nearing its limit. {0} of {1} used. This sync needs {2} more." : "История близка к лимиту. Занято {0} из {1}. Для этой синхронизации нужно ещё {2}.",
            "HistoryWouldExceed" => english ? "History may run out of space. {0} of {1} used. This sync needs {2} more." : "История может переполниться. Занято {0} из {1}. Для этой синхронизации нужно ещё {2}.",
            _ => T(key)
        };
        if (key == "StagePath" && args.Length == 2) return T(args[0]?.ToString() ?? "") + " · " + args[1];
        if (args.Length == 0) return format;
        return string.Format(CultureInfo.GetCultureInfo(english ? "en-US" : "ru-RU"), format, args);
    }
    private static Dictionary<string, string> LoadEnglish()
    {
        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream("Sinh.App.Localization.en.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }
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
