using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Sinh.Settings;

namespace Sinh.App;

public sealed class PairWindow : Window
{
    public IReadOnlyList<FolderPair> Results { get; private set; } = [];
    public PairWindow(FolderPair? original, IReadOnlyList<FolderPair>? existing = null)
    {
        var pair = original ?? new();
        Title = original == null ? "SITHI — новая пара" : "SITHI — изменить пару";
        Width = 650; Height = 700; MinWidth = 520; MinHeight = 450; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        TextBox Field(string title, string value, Panel? host = null)
        {
            host ??= panel;
            host.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 10, 0, 5) });
            var input = new TextBox { Text = value }; host.Children.Add(input);
            System.Windows.Automation.AutomationProperties.SetName(input, title); return input;
        }
        var name = Field("Название", pair.Name);
        var direction = new WrapPanel(); panel.Children.Add(direction);
        var pc = new RadioButton { Content = "ПК → USB", GroupName = "Direction", IsChecked = pair.UsbSide == UsbSide.Destination, Margin = new Thickness(0, 12, 20, 8), MinHeight = 40 };
        var usb = new RadioButton { Content = "USB → ПК", GroupName = "Direction", IsChecked = pair.UsbSide == UsbSide.Source, MinHeight = 40 };
        direction.Children.Add(pc); direction.Children.Add(usb);
        var sources = new FolderSources(pair.Source, original == null); panel.Children.Add(sources);
        var target = Field("Назначение", pair.Destination);
        var pickB = new Button { Content = "Выбрать назначение…", HorizontalAlignment = HorizontalAlignment.Left };
        pickB.Click += (_, _) => { var picker = new OpenFolderDialog(); if (picker.ShowDialog(this) == true) target.Text = picker.FolderName; }; panel.Children.Add(pickB);
        var hint = new TextBlock { Text = "Несколько папок → отдельные копии внутри назначения.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) }; panel.Children.Add(hint);
        panel.Children.Add(new TextBlock { Text = "Режим", Margin = new Thickness(0, 14, 0, 5) });
        var mode = new ComboBox { ItemsSource = new[] { "Копирование обновлений A → B", "Зеркало A → B", "Двусторонний обмен" }.Select(Localizer.T).ToArray(), SelectedIndex = (int)pair.Mode }; panel.Children.Add(mode);
        var deletes = new CheckBox { Content = "Переносить удаления", IsChecked = pair.AllowDeletes }; panel.Children.Add(deletes);
        var history = new CheckBox { Content = "История файлов", IsChecked = pair.History }; panel.Children.Add(history);
        var connect = new CheckBox { Content = "При подключении USB", IsChecked = pair.AutoOnConnect }; panel.Children.Add(connect);
        var watch = new CheckBox { Content = "При изменении файлов", IsChecked = pair.WatchChanges }; panel.Children.Add(watch);
        panel.Children.Add(new TextBlock { Text = Localizer.T("Расписание"), Margin = new Thickness(0, 12, 0, 5) });
        var scheduleKind = new ComboBox
        {
            ItemsSource = new[] { "Без расписания", "Каждый день", "Через день", "Раз в неделю", "Через заданный интервал" }.Select(Localizer.T).ToArray(),
            SelectedIndex = pair.Calendar is { } calendar ? (int)calendar.Frequency + 1 : pair.IntervalMinutes > 0 ? 4 : 0
        };
        System.Windows.Automation.AutomationProperties.SetName(scheduleKind, Localizer.T("Расписание"));
        panel.Children.Add(scheduleKind);
        var calendarFields = new StackPanel();
        panel.Children.Add(calendarFields);
        var clockTime = Field(Localizer.T("Местное время (чч:мм)"), pair.Calendar?.Time.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "09:00", calendarFields);
        var weeklyFields = new StackPanel();
        calendarFields.Children.Add(weeklyFields);
        weeklyFields.Children.Add(new TextBlock { Text = Localizer.T("День недели"), Margin = new Thickness(0, 10, 0, 5) });
        var days = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        var weekday = new ComboBox
        {
            ItemsSource = new[] { "Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота", "Воскресенье" }.Select(Localizer.T).ToArray(),
            SelectedIndex = Array.IndexOf(days, pair.Calendar?.FirstDay.DayOfWeek ?? DayOfWeek.Monday)
        };
        System.Windows.Automation.AutomationProperties.SetName(weekday, Localizer.T("День недели"));
        weeklyFields.Children.Add(weekday);
        var intervalFields = new StackPanel();
        panel.Children.Add(intervalFields);
        var interval = Field(Localizer.T("Интервал, мин · 0 — выключено"), pair.IntervalMinutes.ToString(), intervalFields);
        void ShowScheduleFields()
        {
            calendarFields.Visibility = scheduleKind.SelectedIndex is >= 1 and <= 3 ? Visibility.Visible : Visibility.Collapsed;
            weeklyFields.Visibility = scheduleKind.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            intervalFields.Visibility = scheduleKind.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowScheduleFields();
        scheduleKind.SelectionChanged += (_, _) =>
        {
            if (scheduleKind.SelectedIndex is >= 1 and <= 3) watch.IsChecked = false;
            ShowScheduleFields();
        };
        var exclusions = Field("Исключения · по одному шаблону на строку", string.Join(Environment.NewLine, pair.Exclusions)); exclusions.AcceptsReturn = true; exclusions.Height = 65;
        panel.Children.Add(new TextBlock { Text = "Первый запуск — вручную. Для работы без открытого окна включите автозапуск SITHI.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        var actions = new WrapPanel(); var save = new Button { Content = "Сохранить", IsDefault = true }; var cancel = new Button { Content = "Отмена", IsCancel = true };
        actions.Children.Add(save); actions.Children.Add(cancel); panel.Children.Add(actions);
        var saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        save.Click += async (_, _) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(target.Text)) throw new ArgumentException("Заполните название и оба пути.");
                var roots = FolderSelection.Map(sources.SelectedPaths, target.Text, sources.Grouped);
                var minutes = 0;
                CalendarSyncSchedule? schedule = null;
                if (scheduleKind.SelectedIndex == 4 && (!int.TryParse(interval.Text, out minutes) || minutes < 0 || minutes > 10080))
                    throw new ArgumentException("Интервал: целое число от 0 до 10080 минут.");
                if (scheduleKind.SelectedIndex is >= 1 and <= 3)
                {
                    if (!TimeOnly.TryParseExact(clockTime.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                        throw new ArgumentException("Укажите местное время в формате чч:мм.");
                    var frequency = (CalendarFrequency)(scheduleKind.SelectedIndex - 1);
                    var day = days[weekday.SelectedIndex];
                    schedule = pair.Calendar is { } saved && saved.Frequency == frequency && saved.Time == time &&
                        (frequency != CalendarFrequency.Weekly || saved.FirstDay.DayOfWeek == day)
                        ? saved : CalendarSyncSchedule.Create(frequency, time, day, DateTimeOffset.Now, TimeZoneInfo.Local);
                }
                var side = usb.IsChecked == true ? UsbSide.Source : UsbSide.Destination;
                var automatic = connect.IsChecked == true;
                var selectedMode = (SyncMode)mode.SelectedIndex; var allowDeletes = deletes.IsChecked == true;
                var keepHistory = history.IsChecked == true; var watchChanges = watch.IsChecked == true;
                var title = name.Text.Trim(); var patterns = exclusions.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var parent = Path.GetFullPath(target.Text);
                var draft = new FolderPairDraft(pair, original == null, title, roots, parent, sources.Grouped, side, selectedMode, allowDeletes, keepHistory, automatic, watchChanges, minutes, patterns, schedule);
                saving = true; IsEnabled = false;
                var results = await Task.Run(() => draft.Build(existing ?? []));
                saving = false;
                Results = results; DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show(this, Localizer.Error(ex), "SITHI"); }
            finally { saving = false; IsEnabled = true; }
        };
    }
}
