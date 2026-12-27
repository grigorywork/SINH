using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MaterialDesignThemes.Wpf;
using Sinh.Settings;

namespace Sinh.App;

public sealed partial class SettingsWindow
{
    private ComboBox PairPicker(StackPanel panel)
    {
        var picker = new ComboBox
        {
            ItemsSource = store.Current.Pairs,
            DisplayMemberPath = nameof(FolderPair.Name),
            SelectedIndex = store.Current.Pairs.Count > 0 ? 0 : -1,
            MinHeight = 40,
            Margin = new Thickness(0, 0, 0, 4)
        };
        TextFieldAssist.SetHasLeadingIcon(picker, true);
        TextFieldAssist.SetLeadingIcon(picker, PackIconKind.FolderOutline);
        System.Windows.Automation.AutomationProperties.SetName(picker, Localizer.T("Пары папок"));
        picker.DropDownOpened += (_, _) =>
        {
            var pairs = store.Current.Pairs;
            if (ReferenceEquals(picker.ItemsSource, pairs)) return;
            var id = (picker.SelectedItem as FolderPair)?.Id;
            picker.ItemsSource = pairs;
            picker.SelectedItem = pairs.FirstOrDefault(p => p.Id == id) ?? pairs.FirstOrDefault();
        };
        panel.Children.Add(picker); return picker;
    }
    private UIElement PairsPanel()
    {
        var panel = new StackPanel(); var picker = PairPicker(panel);
        var actions = new PairActionsPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(actions);
        var add = ActionContent.Button("Добавить", PackIconKind.FolderPlusOutline);
        var edit = ActionContent.Button("Изменить", PackIconKind.PencilOutline);
        var remove = ActionContent.Button("Удалить пару", PackIconKind.DeleteOutline);
        remove.SetResourceReference(ForegroundProperty, "Ink");
        remove.SetResourceReference(BorderBrushProperty, "Line");
        var bulk = new Button
        {
            Content = new PackIcon { Kind = PackIconKind.DotsHorizontal, Width = 22, Height = 22 },
            ToolTip = "Действия для всех пар"
        };
        AutomationProperties.SetName(bulk, "Действия для всех пар");
        actions.Children.Add(add); actions.Children.Add(edit); actions.Children.Add(remove);
        actions.Children.Add(bulk);
        async Task Change(Func<Task> action)
        {
            if (!profileChangesAllowed()) { status.Text = Localizer.T("Дождитесь завершения синхронизации."); return; }
            actions.IsEnabled = false;
            try
            {
                var selectedId = (picker.SelectedItem as FolderPair)?.Id;
                await action(); picker.ItemsSource = store.Current.Pairs;
                picker.SelectedItem = store.Current.Pairs.FirstOrDefault(p => p.Id == selectedId) ?? store.Current.Pairs.FirstOrDefault();
            }
            catch (Exception ex) { status.Text = Localizer.Error(ex); }
            finally { actions.IsEnabled = true; }
        }
        add.Click += async (_, _) => await Change(() => FolderPairEditor.EditAsync(this, store, null));
        edit.Click += async (_, _) => { if (picker.SelectedItem is FolderPair pair) await Change(() => FolderPairEditor.EditAsync(this, store, pair)); };
        remove.Click += async (_, _) =>
        {
            if (picker.SelectedItem is not FolderPair pair) return;
            await Change(() => FolderPairRemoval.RemoveAsync(this, store, pair));
        };
        bulk.Click += (_, _) =>
        {
            var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = bulk };
            var enable = new MenuItem
            {
                Header = Localizer.T("Включить запуск при подключении USB для всех пар"),
                Icon = new PackIcon { Kind = PackIconKind.Usb },
                IsEnabled = store.Current.Pairs.Any(pair => !pair.AutoOnConnect)
            };
            var disable = new MenuItem
            {
                Header = Localizer.T("Выключить запуск при подключении USB для всех пар"),
                Icon = new PackIcon { Kind = PackIconKind.Close },
                IsEnabled = store.Current.Pairs.Any(pair => pair.AutoOnConnect)
            };
            enable.Click += async (_, _) => await Change(() => SetUsbOnConnectForAllAsync(true));
            disable.Click += async (_, _) => await Change(() => SetUsbOnConnectForAllAsync(false));
            menu.Items.Add(enable);
            menu.Items.Add(disable);
            menu.Closed += (_, _) => { if (bulk.ContextMenu == menu) bulk.ContextMenu = null; };
            bulk.ContextMenu = menu;
            menu.IsOpen = true;
        };
        return panel;
    }

    private async Task SetUsbOnConnectForAllAsync(bool enabled)
    {
        var systemVolumeId = enabled ? await Task.Run(getSystemVolumeId) : null;
        var (updated, unavailable) = await store.SetAutoOnConnectForPairsAsync(enabled, systemVolumeId);
        status.Text = Localizer.Format(enabled ? "BulkUsbEnabled" : "BulkUsbDisabled", updated);
        if (unavailable > 0)
            status.Text += " " + Localizer.Format("BulkUsbUnavailable", unavailable);
    }

    private UIElement HistoryPanel()
    {
        var panel = new StackPanel();
        Numeric(panel, "Лимит всей истории файлов, МиБ", (int)store.Current.HistoryLimitMiB, 16, 1048576, v => Save(s => s with { HistoryLimitMiB = v }));
        Numeric(panel, "Хранить версии, дней · 0 — вручную", store.Current.HistoryRetentionDays, 0, 3650, v => Save(s => s with { HistoryRetentionDays = v }));
        panel.Children.Add(Text("При синхронизации старые версии удаляются автоматически по заданному сроку хранения."));
        var picker = PairPicker(panel);
        var open = new Button { Content = "История и восстановление", HorizontalAlignment = HorizontalAlignment.Left }; panel.Children.Add(open);
        open.Click += (_, _) =>
        {
            if (!profileChangesAllowed()) { status.Text = Localizer.T("Дождитесь завершения синхронизации."); return; }
            if (picker.SelectedItem is FolderPair selected && store.Current.Pairs.FirstOrDefault(p => p.Id == selected.Id) is { } pair)
                new HistoryWindow(pair, store.Current.HistoryLimitMiB * 1048576) { Owner = this }.ShowDialog();
        };
        return panel;
    }
}
