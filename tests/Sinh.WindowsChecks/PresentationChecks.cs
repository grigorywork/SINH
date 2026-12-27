using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Sinh.App;
using Sinh.Settings;

internal static class PresentationChecks
{
    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Layout(Window window) { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
    internal static async Task RunAsync(SettingsStore store, MainViewModel model, Window window, string directory)
    {
        var sources = new FolderSources(Path.Combine(directory, "first", "A"), true);
        sources.AddPaths([Path.Combine(directory, "second", "B")]);
        Program.Children<CheckBox>(sources).First().IsChecked = false;
        sources.AddPaths([Path.Combine(directory, "third", "C")]);
        Require(sources.Grouped && sources.SelectedPaths.SequenceEqual(new[] { Path.Combine(directory, "second", "B"), Path.Combine(directory, "third", "C") }), "Adding folders from different locations reset unchecked choices");
        var target = Path.Combine(directory, "USB копии " + new string('Ж', 60));
        var pairs = Enumerable.Range(0, 6).Select(i => new FolderPair
        {
            Name = "Папка " + i, Source = Path.Combine(directory, "Место " + i, "Папка " + i), Destination = Path.Combine(target, "Папка " + i),
            Paused = i == 5, Mode = i == 0 ? SyncMode.Mirror : i == 1 ? SyncMode.TwoWay : SyncMode.Updates
        }).ToArray();
        foreach (var pair in pairs)
        {
            Directory.CreateDirectory(pair.Source); Directory.CreateDirectory(pair.Destination);
            await File.WriteAllTextAsync(Path.Combine(pair.Source, "keep.txt"), "source"); await File.WriteAllTextAsync(Path.Combine(pair.Destination, "keep.txt"), "copy");
        }
        await store.UpdateAsync(s => s with { Pairs = pairs, CompactPairs = true, GroupPairs = true }); await Layout(window);
        Require(model.List.View.Groups?.Count == 1 && ((CollectionViewGroup)model.List.View.Groups[0]).ItemCount == 6, "Six common destinations did not form one group");
        var group = model.Pairs[0].FolderGroup;
        Require(group.IsGroup && !group.Expanded && model.Selected == null, "Group is not initially collapsed or hidden row remains selected");
        Program.Capture(window, "folders-collapsed");
        var list = (ListBox)window.FindName("PairsList");
        var header = Program.Children<Expander>(list).Single(e => e.DataContext is CollectionViewGroup);
        Require(((FrameworkElement)header.Header).ActualWidth <= list.ActualWidth, "Long destination header exceeds the viewport");
        foreach (var theme in new[] { Theme.Light, Theme.Dark })
        {
            await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = theme } }); await Layout(window);
            var caption = Program.Children<TextBlock>(header).First(t => t.Text == group.Path);
            Require(((SolidColorBrush)caption.Foreground).Color == ((SolidColorBrush)window.FindResource("Ink")).Color, "Group heading lost readable theme foreground");
        }
        Program.Capture(window, "folders-collapsed");
        group.Expanded = true;
        await Layout(window);
        var firstPair = model.Pairs[0];
        list.ScrollIntoView(firstPair);
        ListBoxItem? firstRow = null;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Layout(window);
            firstRow = Program.Children<ListBoxItem>(list).FirstOrDefault(e => e.DataContext == firstPair && e.IsVisible && e.ActualHeight > 0);
            if (firstRow != null) break;
            await Task.Delay(25);
        }
        if (firstRow == null) throw new InvalidOperationException("Expanding the group did not realize its first row");
        model.Selected = firstPair;
        var compact = firstRow.ActualHeight;
        Require(compact >= 40, "Compact view shrank touch targets");
        // Let Material Design finish expanding the group before capturing the palettes.
        if (WindowMotion.Enabled) await Task.Delay(TimeSpan.FromMilliseconds(350));
        var original = store.Current.Appearance;
        var frame = (Border)window.FindName("PairsFrame");
        Require(frame.CornerRadius.TopLeft == 10 && frame.BorderThickness.Left == 1, "The rounded list frame is missing");
        foreach (var (theme, color, accent, file) in new[]
        {
            (Theme.Graphite, Color.FromRgb(30, 36, 41), Color.FromRgb(102, 219, 203), "graphite-ru"),
            (Theme.WarmLight, Color.FromRgb(246, 243, 235), Color.FromRgb(8, 121, 119), "warm-light-ru")
        })
        {
            await store.UpdateAsync(s => s with
            {
                Appearance = original with { Theme = theme, Accent = "Theme", Language = "ru", Scale = 1 }
            });
            await Layout(window);
            var surface = (SolidColorBrush)window.FindResource("Surface");
            var outline = (SolidColorBrush)window.FindResource("Accent");
            var selected = Program.Children<ListBoxItem>(list).Single(row => row.IsSelected);
            var rowOutline = (Border)selected.Template.FindName("RowOutline", selected);
            var rowBrush = selected.IsKeyboardFocusWithin ? window.FindResource("FocusOutline") : outline;
            Require(SystemParameters.HighContrast || (surface.Color == color && outline.Color == accent), "New theme colors did not reach WPF");
            Require(rowOutline.CornerRadius.TopLeft == 6 && rowOutline.BorderThickness.Left >= 1 && ReferenceEquals(rowOutline.BorderBrush, rowBrush),
                "The selected row lost its rounded accent outline");
            Program.Capture(window, file);
        }
        await store.UpdateAsync(s => s with { Appearance = original }); await Layout(window);
        Console.WriteLine("PASS Graphite and Warm Light themes, rounded list and selected row outline");
        var profiles = store.Current.Pairs;
        var mark = (Image)window.Template.FindName("BrandIcon", window);
        var icon = window.Icon;
        await store.UpdateAsync(s => s with { CompactPairs = false }); await Layout(window);
        var detailed = Program.Children<ListBoxItem>(list).First(e => e.DataContext == model.Pairs[0]).ActualHeight;
        Require(detailed > compact + 20 && ReferenceEquals(profiles, store.Current.Pairs) && ReferenceEquals(group, model.Pairs[0].FolderGroup) && group.Expanded, "Density did not shrink rows or changed profiles/expansion");
        Require(ReferenceEquals(mark.Source, icon) && ReferenceEquals(window.Icon, icon), "The detailed view changed the SITHI icon");
        await store.UpdateAsync(s => s with { CompactPairs = true }); await Layout(window); Program.Capture(window, "folders-compact-expanded");
        Require(ReferenceEquals(mark.Source, icon) && ReferenceEquals(window.Icon, icon), "The compact view changed the SITHI icon");
        Require(window.Title == "SITHI" && typeof(Sinh.App.App).Assembly.GetName().Name == "SITHI" &&
            Path.GetFileName(Sinh.App.App.DataDirectory) == "SINH" && NativeIdentity.AppId == "SINH.FolderSync.Desktop",
            "Product rename lost its display name or compatibility identity");
        model.Pairs[0].SetSizes(1024, 2048);
        await store.UpdateAsync(s => s with { MiniPairs = true }); await Layout(window);
        Require(ReferenceEquals(mark.Source, icon) && ReferenceEquals(window.Icon, icon), "The mini view changed the SITHI icon");
        var mini = Program.Children<ListBoxItem>(list).First(e => e.DataContext == model.Pairs[0]);
        var miniCheck = Program.Children<CheckBox>(mini).Single();
        Require(model.List.Mini && mini.ActualHeight < compact && miniCheck.ActualHeight >= 40 &&
            Program.Children<TextBlock>(mini).Any(t => t.Text == model.Pairs[0].Sizes) &&
            System.Windows.Automation.AutomationProperties.GetHelpText((DependencyObject)miniCheck.Parent).Contains(pairs[0].Source),
            "Mini density clipped controls, paths, or sizes");
        var actions = Program.Children<PairActionsButton>(mini).Single();
        Require(actions.ActualHeight >= 40 && actions.ActualWidth >= 40 &&
            System.Windows.Automation.AutomationProperties.GetName(actions) == Localizer.T("Действия пары"),
            "The pair menu lost its accessible label or touch target");
        var menu = new ContextMenu();
        ((MainWindow)window).AddPairActions(menu, model.Pairs[0]);
        var expectedActions = new[] { "Типы файлов…", "Скопировать список передачи", "Сравнить и проверить место",
            "Восстановление после зеркала", "Безопасно извлечь USB" }.Select(Localizer.T);
        Require(menu.Items.OfType<MenuItem>().Select(i => i.Header.ToString()).SequenceEqual(expectedActions),
            "Optional commands are missing from the pair menu");
        var text = MainWindow.FormatTransfer("Объект", new(DateTimeOffset.Now,
            [new("Новый.pdf", false, false), new("Ведомость.xlsx", true, true)]));
        Require(text.Contains(Localizer.T("Добавлены")) && text.Contains(Localizer.T("Обновлены")) &&
            text.Contains("Новый.pdf · A → B") && text.Contains("Ведомость.xlsx · B → A"), "Clipboard report lost files or directions");
        using (var recreated = new MainViewModel(store)) Require(recreated.List.Mini, "Mini preference lost on reconstruction");
        Program.Capture(window, "folders-mini-expanded");
        await store.UpdateAsync(s => s with { MiniPairs = false }); await Layout(window);
        group.Expanded = false; Require(model.Selected == null, "Collapsing a group left hidden deletion target selected");
        model.Pairs[0].Status = "Ошибка";
        Require(group.Summary.Contains(Localizer.Format("GroupErrors", 1)), "Collapsed group hides errors");
        model.Pairs[0].Status = "Готово";
        model.Pairs[0].Toggle.Execute(null); await store.FlushAsync(); await Layout(window);
        Require(!group.Expanded && store.Current.Pairs[0].Paused && !store.Current.Pairs[1].Paused, "Unchecking changed another profile or expanded the group");
        using (var runner = new MainViewModel(store))
        {
            var visited = new List<Guid>(); runner.Selected = runner.Pairs[1];
            runner.RunPair = (row, _) => { Require(!runner.Remove.CanExecute(null), "Removal allowed during batch"); visited.Add(row.Pair.Id); return Task.FromResult(true); };
            await runner.RunSelectionAsync();
            Require(visited.SequenceEqual(pairs.Where((_, i) => i != 0 && i != 5).Select(p => p.Id)), "Collapsed groups changed checked batch execution");
        }
        group.Expanded = true; await Layout(window); model.Selected = model.Pairs[1];
        Require(model.Remove.CanExecute(null), "Main removal action missing"); model.Busy = true;
        Require(!model.Remove.CanExecute(null), "Removal allowed during synchronization"); model.Busy = false;
        await FolderPairRemoval.RemoveConfirmedAsync(store, pairs[1].Id); await Layout(window);
        Require(model.Pairs.Count == 5 && model.Pairs.All(p => p.Pair.Id != pairs[1].Id), "Confirmed removal did not update the list");
        foreach (var pair in pairs) Require(await File.ReadAllTextAsync(Path.Combine(pair.Source, "keep.txt")) == "source" && await File.ReadAllTextAsync(Path.Combine(pair.Destination, "keep.txt")) == "copy", "Removing profile touched synchronized files");
        await store.UpdateAsync(s => s with { GroupPairs = false, CompactPairs = false }); await Layout(window);
        using (var recreated = new MainViewModel(store)) Require(!recreated.List.Grouped && !recreated.List.Compact && recreated.Pairs.Count == 5, "Preferences lost after model recreation");
        await store.UpdateAsync(s => s with { Pairs = [], CompactPairs = true, GroupPairs = true }); await Layout(window);
        Console.WriteLine("PASS six-folder collapse, compact/detailed density, hidden pair actions, transfer list, long header, live errors/checks, hidden selection, batch and removal without file deletion");
        await CheckBulkUsbAsync(window, directory);
    }

    private static async Task CheckBulkUsbAsync(Window owner, string directory)
    {
        using var store = new SettingsStore(Path.Combine(directory, "bulk-usb.json"));
        var system = Guid.NewGuid();
        var template = new FolderPair
        {
            Source = Path.Combine(directory, "source"), Destination = Path.Combine(directory, "usb"),
            Name = "Тестовая пара " + new string('Ж', 45),
            UsbId = Guid.NewGuid(), UsbRelativePath = "usb"
        };
        await store.UpdateAsync(s => s with
        {
            Pairs =
            [
                template,
                template with { Id = Guid.NewGuid(), UsbId = Guid.NewGuid(), Paused = true },
                template with { Id = Guid.NewGuid(), UsbId = system }
            ]
        });

        var allowed = false;
        var volumeReads = 0;
        var settings = new SettingsWindow(store, () => allowed, () => { Interlocked.Increment(ref volumeReads); return system; })
        {
            Owner = owner
        };
        settings.Width = settings.MinWidth;
        settings.Height = settings.MinHeight;
        settings.Show();
        try
        {
            await Layout(settings);
            var section = Program.Children<Expander>(settings).Single(e => Equals(e.Header, Localizer.T("Пары папок")));
            section.IsExpanded = true;
            using (var loaded = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                while (section.Content is not StackPanel { IsLoaded: true, IsVisible: true })
                    await Task.Delay(20, loaded.Token);
            var panel = (StackPanel)section.Content;
            var picker = panel.Children.OfType<ComboBox>().Single();
            var actions = panel.Children.OfType<PairActionsPanel>().Single();
            await Layout(settings);
            Require(panel.ActualWidth > 0 && panel.IsArrangeValid, "Narrow settings panel is still collapsed after layout");
            var pickerBounds = picker.TransformToAncestor(panel).TransformBounds(new Rect(picker.RenderSize));
            var actionBounds = actions.Children.OfType<Button>().Select(actionButton =>
                actionButton.TransformToAncestor(panel).TransformBounds(new Rect(actionButton.RenderSize))).ToArray();
            Program.Capture(settings, "settings-pairs-narrow");
            Require(actionBounds.Length == 4 && actionBounds.All(bounds =>
                bounds.Top - pickerBounds.Bottom >= 7.5 && bounds.Right <= panel.ActualWidth + 1),
                $"The dropdown and actions touch or overflow. Panel width {panel.ActualWidth}, picker {pickerBounds}, buttons {string.Join(" | ", actionBounds)}");
            for (var i = 0; i < actionBounds.Length; i++)
                for (var j = i + 1; j < actionBounds.Length; j++)
                    Require(!actionBounds[i].IntersectsWith(actionBounds[j]), "Pair action buttons overlap");
            picker.SelectedIndex = 1;
            var selected = ((FolderPair)picker.SelectedItem).Id;
            var button = actions.Children.OfType<Button>()
                .Single(b => AutomationProperties.GetName(b) == Localizer.T("Действия для всех пар"));
            Require(Equals(button.ToolTip, Localizer.T("Действия для всех пар")) && button.MinHeight >= 40 && button.Focusable,
                "Bulk USB options lost their accessible name, tooltip or hit area");
            const string enable = "Включить запуск при подключении USB для всех пар";
            const string disable = "Выключить запуск при подключении USB для всех пар";

            Select(enable);
            await Layout(settings);
            Require(volumeReads == 0 && store.Current.Pairs.All(p => !p.AutoOnConnect), "Bulk enable ran while profile edits were disallowed");

            allowed = true;
            Select(enable);
            await WaitForSaveAsync();
            Require(volumeReads == 1 && store.Current.Pairs.Select(p => p.AutoOnConnect).SequenceEqual(new[] { true, true, false }) &&
                store.Current.Pairs[1].Paused && ((FolderPair)picker.SelectedItem).Id == selected,
                "Bulk enable changed a system profile, pause or the selected row");
            var mounted = new Dictionary<Guid, string> { [template.UsbId!.Value] = directory };
            Require(WindowsVolumes.Resolve(store.Current.Pairs[0], mounted)?.Destination == Path.Combine(directory, "usb") &&
                WindowsVolumes.Resolve(store.Current.Pairs[1], mounted) == null,
                "A bulk-enabled profile resolved using a different USB volume");
            Program.Capture(settings, "settings-bulk-usb");

            Select(disable);
            await WaitForSaveAsync();
            Require(volumeReads == 1 && store.Current.Pairs.All(p => !p.AutoOnConnect) && ((FolderPair)picker.SelectedItem).Id == selected,
                "Bulk disable probed drives, missed a profile or lost selection");
            Console.WriteLine("PASS separated controls at minimum settings width, accessible bulk USB menu, edit guard, pause and selection preservation");

            void Select(string caption)
            {
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var menu = button.ContextMenu ?? throw new InvalidOperationException("The bulk menu did not open.");
                var action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Localizer.T(caption)));
                Require(action.IsEnabled, "An applicable bulk USB operation was disabled");
                action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false;
            }

            async Task WaitForSaveAsync()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!button.IsEnabled) await Task.Delay(20, timeout.Token);
                await Layout(settings);
            }
        }
        finally
        {
            await store.FlushAsync();
            settings.Close();
        }
    }
}
