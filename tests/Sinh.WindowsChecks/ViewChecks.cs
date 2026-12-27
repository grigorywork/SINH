using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sinh.App;
using Sinh.Settings;

internal static class ViewChecks
{
    internal static async Task RunAsync(SettingsStore store, MainViewModel model, Window owner, string directory)
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException(reason);
        }
        static async Task Layout(Window window)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        var original = store.Current.Appearance;
        var pairs = new[] { "Сметы", "Чертежи", "Документы" }.Select(name => new FolderPair
        {
            Name = name, Source = Path.Combine(directory, name), Destination = Path.Combine(directory, "USB", name)
        }).ToArray();
        await store.UpdateAsync(s => s with { Pairs = pairs, GroupPairs = false,
            Appearance = original with { Language = "ru", Scale = 1, Theme = Theme.Dark } });
        await Layout(owner);
        Check(model.Status == Localizer.Format("GroupIncluded", 3, 3), "Stale first-run hint on a populated list");
        using (var reopened = new MainViewModel(store))
            Check(reopened.Status == model.Status, "Loaded profiles still show first-run guidance");
        var first = model.Pairs[0];
        var resets = 0;
        void CountResets(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
        }
        model.List.View.CollectionChanged += CountResets;
        var success = DateTimeOffset.UtcNow;
        await store.UpdateAsync(s => s with { Pairs = s.Pairs.Select((p, i) => i == 0 ? p with { LastSuccess = success } : p).ToArray() });
        await Layout(owner);
        model.List.View.CollectionChanged -= CountResets;
        Check(resets == 0 && ReferenceEquals(first, model.Pairs[0]) && first.Pair.LastSuccess == success,
            "Last success refreshed the entire list or lost the timestamp");
        Check(first.SourceLabel != first.DestinationLabel && first.DestinationLabel.EndsWith(@"USB\Сметы") &&
            first.Details.Contains(first.DestinationPath) && PairViewModel.CompactPath(@"E:\ПТО") == @"E:\ПТО", "Ambiguous long paths or missing original path");
        // Exercise real status bindings on temporary profiles without touching a drive.
        first.Status = "Готово";
        model.Pairs[1].Status = "Готово";
        model.Pairs[2].SetStatus("ChangeCount", 3);
        await Layout(owner);
        var readyMarks = Program.Children<MaterialDesignThemes.Wpf.PackIcon>(owner)
            .Count(icon => icon.IsVisible && icon.Kind == MaterialDesignThemes.Wpf.PackIconKind.CheckCircleOutline);
        Check(readyMarks == 2, "Ready status markers are missing or attached to the wrong rows");
        await Program.WaitForReveal(owner, (UIElement)owner.FindName("PairsFrame"));
        var previousHeight = owner.Height;
        owner.Height = 540;
        await Layout(owner);
        Program.Capture(owner, "pairs-ru");
        owner.Height = previousHeight;
        foreach (var row in model.Pairs) row.Status = "Ручной запуск";
        var editor = new PairWindow(null) { Owner = owner };
        editor.Show();
        await Layout(editor);
        var source = Program.Children<FolderSources>(editor).Single();
        var target = Program.Children<TextBox>(editor).Single(t => AutomationProperties.GetName(t) == "Назначение");
        source.SinglePath = pairs[0].Source;
        target.Text = pairs[0].Destination;
        var swap = Program.Children<Button>(editor).Single(b => AutomationProperties.GetName(b) == "Поменять местами");
        swap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(target.Text == pairs[0].Source && source.SinglePath == pairs[0].Destination &&
            Program.Children<DeviceGlyph>(source).Single().Usb, "Swap lost source, destination or USB side");
        swap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Equals(target.ToolTip, target.Text) && Program.Children<TextBox>(source).Any(t => Equals(t.ToolTip, source.SinglePath)), "Missing full path in editor tooltip");
        Check(Program.Children<PathField>(editor).Count() == 2, "Path fields lost their shared outline");
        await Program.WaitForReveal(editor);
        await Layout(editor);
        var shortPaths = Program.Children<PathField>(editor).SelectMany(Program.Children<TextBlock>)
            .Where(item => item.IsVisible).Select(item => item.Text).ToArray();
        Check(shortPaths.Contains(first.SourceLabel) && shortPaths.Contains(first.DestinationLabel),
            "Long editor paths do not identify their distinct folders: " + string.Join(", ", shortPaths));
        Program.Capture(editor, "editor-ru");
        target.Focus();
        await Layout(editor);
        Check(target.Opacity == 1 && target.Text == first.DestinationPath, "Focusing an abbreviated path lost its editable value");
        Program.Children<CheckBox>(editor).Single(b => Equals(b.Content, "При подключении USB")).IsChecked = true;
        await Layout(editor);
        Check(Program.Children<Expander>(editor).Single().IsExpanded &&
            Program.Children<RadioButton>(editor).Single(b => Equals(b.Content, "USB в назначении")).IsChecked == true,
            "Choosing USB did not expose the selected drive setting");
        source.AddPaths([pairs[1].Source]);
        Check(!swap.IsEnabled, "Multi-source destination could be swapped");
        editor.Close();
        var direction = new DirectionWindow(pairs[0].Source, pairs[0].Destination, UsbSide.Destination) { Owner = owner };
        direction.Show();
        await Layout(direction);
        Check(Program.Children<Button>(direction).Any(b => AutomationProperties.GetName(b) == "С флешки на компьютер" &&
            AutomationProperties.GetHelpText(b) == pairs[0].Destination + " → " + pairs[0].Source), "USB destination direction is wrong");
        await Program.WaitForReveal(direction);
        Program.Capture(direction, "direction-ru");
        direction.Close();
        foreach (var scale in new[] { 1.25, 1.5, 2.0 })
        {
            var settings = new SettingsWindow(store) { Width = 1040, Height = 820, Owner = owner };
            ((FrameworkElement)settings.Content).LayoutTransform = new ScaleTransform(scale, scale);
            settings.Show();
            await Layout(settings);
            Check(!((Button)settings.Template.FindName("SettingsButton", settings)).IsVisible,
                "Main title actions leaked into a dialog");
            var section = Program.Children<Expander>(settings).Single(e => Equals(e.Header, "Пары папок"));
            section.IsExpanded = true;
            if (scale == 2.0) Thread.Sleep(365); // simulate a delayed first rendering pass
            await Layout(settings);
            var panel = (StackPanel)section.Content;
            var picker = panel.Children.OfType<ComboBox>().Single();
            var actions = panel.Children.OfType<PairActionsPanel>().Single();
            Rect Bounds(FrameworkElement element) => element.TransformToAncestor(panel).TransformBounds(new Rect(element.RenderSize));
            var boxes = actions.Children.OfType<Button>().Select(Bounds).ToArray();
            Check(boxes.Length == 4 && boxes.All(b => b.Width >= 40 && b.Height >= 40 &&
                b.Top - Bounds(picker).Bottom >= 7 && b.Right <= panel.ActualWidth + 1), "Action clipping at " + scale);
            for (var i = 0; i < boxes.Length; i++)
                Check(!boxes.Skip(i + 1).Any(b => b.IntersectsWith(boxes[i])), "Overlap at " + scale);
            var layout = (DockPanel)settings.Content;
            var viewport = layout.Children.OfType<ScrollViewer>().Single();
            var done = layout.Children.OfType<Button>().Single(button => button.IsCancel);
            var doneBounds = done.TransformToAncestor(layout).TransformBounds(new Rect(done.RenderSize));
            Check(doneBounds.Top >= viewport.ActualHeight - 1 && doneBounds.Bottom <= layout.ActualHeight + 1 &&
                doneBounds.Right <= layout.ActualWidth + 1, $"Done action clipped at {scale}: {doneBounds}");
            var visible = actions.TransformToAncestor(viewport).TransformBounds(new Rect(actions.RenderSize));
            Check(visible.Top >= -1 && visible.Bottom <= viewport.ActualHeight + 1,
                $"Actions are outside the viewport at {scale}: {visible}, {viewport.RenderSize}");
            Check(boxes[2].Top == boxes[3].Top, "More button was orphaned");
            await Program.WaitForReveal(settings, panel);
            Program.Capture(settings, "pairs-layout-" + (int)(scale * 100));
            settings.Close();
        }
        var run = model.RunPair;
        try
        {
            model.RunPair = (pair, _) =>
            {
                model.RecordTransfer(pair, DateTimeOffset.UtcNow, 4, 2, 0);
                return Task.FromResult(true);
            };
            var panel = (ContentControl)owner.FindName("ResultPanel");
            var list = (ListBox)owner.FindName("PairsList");
            var selected = list.SelectedItem;
            await model.RunSelectionAsync();
            await Layout(owner);
            Check(list.IsVisible && ReferenceEquals(list.SelectedItem, selected) && !panel.IsVisible && panel.Content == null &&
                model.Receipts.Count == 0 && model.AddedFiles == 0 && model.Status == Localizer.Format("GroupIncluded", 3, 3),
                "Default completion replaced the list or retained a summary");
            Program.Capture(owner, "tray-only-ru");

            async Task ToggleSummary(bool enable)
            {
                var settings = new SettingsWindow(store) { Owner = owner };
                settings.Show();
                await Layout(settings);
                var section = Program.Children<Expander>(settings).Single(e => Equals(e.Header, "Дополнительно"));
                section.IsExpanded = true;
                await Layout(settings);
                var toggle = Program.Children<CheckBox>(section).Single(box => Equals(box.Content, "Экран итогов"));
                Check(toggle.IsChecked == !enable, "Summary setting did not persist");
                toggle.BringIntoView();
                await Layout(settings);
                if (enable) Program.Capture(settings, "summary-setting-ru");
                toggle.IsChecked = enable;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await store.FlushAsync();
                await Layout(settings);
                Check(store.Current.ShowSyncSummary == enable && store.Current.NotifySuccess,
                    "Changing the summary affected tray notifications");
                settings.Close();
                await Layout(owner);
            }

            await ToggleSummary(true);
            await model.RunSelectionAsync();
            await Layout(owner);
            Check(panel.IsVisible && model.AddedFiles == 12 && model.UpdatedFiles == 6, "Missing optional completion view");
            await Program.WaitForReveal(owner, panel);
            Program.Capture(owner, "batch-ru");
            Program.Children<Button>(panel).Single(b => Equals(b.Content, "К списку пар")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Layout(owner);
            Check(!model.HasResult && panel.Content == null && model.ShowList, "Return did not release result content");
            await model.RunSelectionAsync();
            await Layout(owner);
            await ToggleSummary(false);
            Check(list.IsVisible && !model.HasResult && panel.Content == null && model.Receipts.Count == 0,
                "Disabling the open summary did not restore the list");
            model.RunPair = (_, _) => Task.FromResult(false);
            await model.RunSelectionAsync();
            Check(!model.HasResult && model.Receipts.Count == 0 && model.ShowList, "Failed selection displayed success");
        }
        finally { model.RunPair = run; }
        await store.UpdateAsync(s => s with { Pairs = [], GroupPairs = true, Appearance = original });
        await Layout(owner);
        Check(model.Status == Localizer.T("Можно добавить сразу несколько папок."), "Removing all pairs left stale guidance");
        Console.WriteLine("PASS first run, source swap, grouped safety, USB direction, 125/150/200 layout transforms, tray-only default and optional summary");
    }
}
