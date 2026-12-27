using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PackIconKind = MaterialDesignThemes.Wpf.PackIconKind;
using Sinh.Settings;

namespace Sinh.App;

public sealed class PairWindow : SithiWindow
{
    public IReadOnlyList<FolderPair> Results { get; private set; } = [];
    public PairWindow(FolderPair? original, IReadOnlyList<FolderPair>? existing = null)
    {
        var pair = original ?? new();
        Title = original == null ? "SITHI — новая пара" : "SITHI — изменить пару";
        Width = 720; Height = 660; MinWidth = 520; MinHeight = 450; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24, 16, 24, 8) };
        var layout = new DockPanel();
        Content = layout;
        var actions = new WrapPanel { Margin = new Thickness(24, 4, 16, 12), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var header = new DockPanel();
        var swap = ActionContent.Button("Поменять местами", PackIconKind.SwapHorizontal);
        swap.SetResourceReference(StyleProperty, "LinkAction");
        DockPanel.SetDock(swap, Dock.Right);
        header.Children.Add(swap);
        var heading = new TextBlock { Text = "Папки для синхронизации", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        heading.SetResourceReference(FontSizeProperty, "SectionFontSize");
        header.Children.Add(heading);
        panel.Children.Add(header);
        TextBox Field(string title, string value, Panel? host = null)
        {
            host ??= panel;
            host.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 10, 0, 5) });
            var input = new TextBox { Text = value }; host.Children.Add(input);
            System.Windows.Automation.AutomationProperties.SetName(input, title); return input;
        }
        var direction = new WrapPanel();
        var pc = new RadioButton { Content = "USB в назначении", GroupName = "Direction", IsChecked = pair.UsbSide == UsbSide.Destination, Margin = new Thickness(0, 12, 20, 8), MinHeight = 40 };
        var usb = new RadioButton { Content = "USB в источнике", GroupName = "Direction", IsChecked = pair.UsbSide == UsbSide.Source, MinHeight = 40 };
        direction.ToolTip = "Укажите, где находится USB. Чтобы изменить направление копирования, поменяйте папки местами.";
        direction.Children.Add(pc); direction.Children.Add(usb);
        var sources = new FolderSources(pair.Source, original == null); panel.Children.Add(sources);
        panel.Children.Add(new TextBlock { Text = "↓  Назначение", Margin = new Thickness(0, 8, 0, 5) });
        var target = new TextBox { Text = pair.Destination };
        target.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBox.Text)) { Source = target });
        System.Windows.Automation.AutomationProperties.SetName(target, "Назначение");
        var pickB = new Button { Content = ActionContent.Icon(PackIconKind.FolderOpenOutline), ToolTip = "Выбрать назначение…", Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(pickB, "Выбрать назначение…");
        var destination = new PathField(target, pickB);
        panel.Children.Add(destination);
        void RefreshDevices()
        {
            sources.ShowUsb(usb.IsChecked == true);
            destination.ShowUsb(usb.IsChecked != true);
        }
        pc.Checked += (_, _) => RefreshDevices();
        usb.Checked += (_, _) => RefreshDevices();
        RefreshDevices();
        pickB.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog();
            if (picker.ShowDialog(this) == true) target.Text = picker.FolderName;
        };
        swap.Click += (_, _) =>
        {
            if (sources.Grouped) return;
            (sources.SinglePath, target.Text) = (target.Text, sources.SinglePath);
            if (pc.IsChecked == true) usb.IsChecked = true;
            else pc.IsChecked = true;
        };
        var hint = new TextBlock { Text = "Несколько папок → отдельные копии внутри назначения.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) }; panel.Children.Add(hint);
        hint.Visibility = Visibility.Collapsed;
        sources.SelectionChanged += () =>
        {
            swap.IsEnabled = !sources.Grouped;
            hint.Visibility = sources.Grouped ? Visibility.Visible : Visibility.Collapsed;
        };
        var choices = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 6) };
        panel.Children.Add(choices);
        var modePanel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var schedulePanel = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        choices.Children.Add(modePanel);
        choices.Children.Add(schedulePanel);
        choices.SizeChanged += (_, e) => { if (e.WidthChanged) choices.Columns = e.NewSize.Width < 550 ? 1 : 2; };
        modePanel.Children.Add(new TextBlock { Text = "Режим", Margin = new Thickness(0, 0, 0, 5) });
        var mode = new ComboBox { ItemsSource = new[] { "Обновления", "Зеркало A → B", "Двусторонний обмен" }.Select(Localizer.T).ToArray(), SelectedIndex = (int)pair.Mode }; modePanel.Children.Add(mode);
        System.Windows.Automation.AutomationProperties.SetName(mode, "Режим");
        var options = new StackPanel();
        var flags = new WrapPanel();
        panel.Children.Add(flags);
        var deletes = new CheckBox { Content = "Переносить удаления", IsChecked = pair.AllowDeletes };
        var history = new CheckBox { Content = "История файлов", IsChecked = pair.History }; options.Children.Add(history);
        var connect = new CheckBox { Content = "При подключении USB", IsChecked = pair.AutoOnConnect, Margin = new Thickness(0, 0, 24, 0) };
        flags.Children.Add(connect);
        flags.Children.Add(deletes);
        var watch = new CheckBox { Content = "При изменении файлов", IsChecked = pair.WatchChanges }; options.Children.Add(watch);
        schedulePanel.Children.Add(new TextBlock { Text = Localizer.T("Расписание"), Margin = new Thickness(0, 0, 0, 5) });
        var scheduleKind = new ComboBox
        {
            ItemsSource = new[] { "Без расписания", "Каждый день", "Через день", "Раз в неделю", "Через заданный интервал" }.Select(Localizer.T).ToArray(),
            SelectedIndex = pair.Calendar is { } calendar ? (int)calendar.Frequency + 1 : pair.IntervalMinutes > 0 ? 4 : 0
        };
        System.Windows.Automation.AutomationProperties.SetName(scheduleKind, Localizer.T("Расписание"));
        MaterialDesignThemes.Wpf.TextFieldAssist.SetHasLeadingIcon(mode, true);
        MaterialDesignThemes.Wpf.TextFieldAssist.SetLeadingIcon(mode, PackIconKind.ContentCopy);
        MaterialDesignThemes.Wpf.TextFieldAssist.SetHasLeadingIcon(scheduleKind, true);
        MaterialDesignThemes.Wpf.TextFieldAssist.SetLeadingIcon(scheduleKind, PackIconKind.CalendarOutline);
        schedulePanel.Children.Add(scheduleKind);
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
        var name = Field("Название", pair.Name);
        // The source and destination icons always show the current device assignment.
        options.Children.Insert(0, direction);
        var more = new Expander { Header = "Ещё", Content = options, Tag = PackIconKind.DotsHorizontal, Margin = new Thickness(0, 12, 0, 0),
            IsExpanded = pair.AutoOnConnect || pair.WatchChanges || !pair.History || pair.Exclusions.Count > 0 };
        more.SetResourceReference(StyleProperty, "SettingsSection");
        panel.Children.Add(more);
        connect.Checked += (_, _) => { more.IsExpanded = true; direction.BringIntoView(); };
        var exclusions = Field("Исключения · по одному шаблону на строку", string.Join(Environment.NewLine, pair.Exclusions), options); exclusions.AcceptsReturn = true; exclusions.Height = 65;
        options.Children.Add(new TextBlock { Text = "Первый запуск — вручную. Для работы без открытого окна включите автозапуск SITHI.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) });
        var save = ActionContent.Button("Сохранить пару", PackIconKind.Check, true);
        save.IsDefault = true;
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        cancel.SetResourceReference(StyleProperty, "QuietAction");
        actions.Children.Add(cancel); actions.Children.Add(save);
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
