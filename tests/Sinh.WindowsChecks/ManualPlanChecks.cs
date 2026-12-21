using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;
using SyncMode = Sinh.Settings.SyncMode;

internal static class ManualPlanChecks
{
    internal static async Task RunAsync(string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "manual-plan")).FullName;
        FolderPair CreatePair(string name, SyncMode mode)
        {
            var source = Directory.CreateDirectory(Path.Combine(root, name, "A")).FullName;
            var destination = Directory.CreateDirectory(Path.Combine(root, name, "B")).FullName;
            File.WriteAllText(Path.Combine(source, "report.txt"), name);
            return new() { Name = name, Source = source, Destination = destination, Mode = mode, AllowDeletes = mode == SyncMode.Mirror };
        }

        var updates = CreatePair("updates", SyncMode.Updates);
        var mirror = CreatePair("mirror", SyncMode.Mirror);
        var obsolete = Path.Combine(mirror.Destination, "obsolete.txt");
        await File.WriteAllTextAsync(obsolete, "previous version");
        using var store = new SettingsStore(Path.Combine(root, "settings.json"));
        await store.UpdateAsync(s => s with { Pairs = [updates, mirror], ShowSyncSummary = true });
        using var model = new MainViewModel(store);
        using var coordinator = new SyncCoordinator(model, new StateStore(Path.Combine(root, "data")));

        var dialogs = 0;
        var sawApplyIcon = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<PlanWindow>().FirstOrDefault(w => w.IsVisible && w.IsLoaded);
            if (dialog == null) return;
            dialogs++;
            sawApplyIcon |= Program.Children<Button>(dialog).Any(b => b.IsDefault && AutomationProperties.GetName(b) == Localizer.T("Применить этот план") &&
                Program.Children<PackIcon>(b).Any(icon => icon.Kind == PackIconKind.Check));
            dialog.DialogResult = false;
        };
        timer.Start();
        try
        {
            await model.RunSelectionAsync();
            Require(model.HasResult && model.AddedFiles == 2 && model.UpdatedFiles == 0 && model.DeletedItems == 1, "Batch receipt lost copies or mirror deletion");
            var list = await MainWindow.FormatBatchAsync(model.Receipts, coordinator.LoadTransferAsync);
            Require(list != null && list.Contains("updates") && list.Contains("mirror") && list.Split("report.txt").Length == 3, "Combined report omitted one pair");
            var stale = model.Receipts[0] with { CompletedAt = DateTimeOffset.MinValue };
            Require(await MainWindow.FormatBatchAsync([stale], coordinator.LoadTransferAsync) == null, "Reused a different run's report");
            await model.RunSelectionAsync();
            Require(model.HasResult && model.AddedFiles == 0 && model.UpdatedFiles == 0 && model.Receipts.Count == 0, "Empty sync reused earlier files");
            var copied = Path.Combine(updates.Destination, "report.txt");
            Require(dialogs == 0 && await File.ReadAllTextAsync(copied) == "updates" &&
                await File.ReadAllTextAsync(Path.Combine(mirror.Destination, "report.txt")) == "mirror" &&
                !File.Exists(obsolete) && model.Status == Localizer.Format("GroupIncluded", 2, 2),
                "Selected update and mirror pairs did not finish without a confirmation");

            await File.WriteAllTextAsync(Path.Combine(updates.Source, "report.txt"), "updated contents");
            Require(await model.RunPair!(model.Pairs[0], false) && dialogs == 1 && !sawApplyIcon && await File.ReadAllTextAsync(copied) == "updates",
                "Explicit Compare did not open a read-only plan with manual confirmation disabled");

            var settings = new SettingsWindow(store) { Owner = Application.Current.MainWindow };
            settings.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var additional = Program.Children<Expander>(settings).Single(e => Equals(e.Header, Localizer.T("Дополнительно")));
            additional.IsExpanded = true;
            additional.BringIntoView();
            CheckBox? toggle = null;
            for (var attempt = 0; attempt < 80; attempt++)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                settings.UpdateLayout();
                toggle = Program.Children<CheckBox>(additional).SingleOrDefault(b =>
                    b.IsLoaded && b.IsVisible && Equals(b.Content, Localizer.T("Показывать план при ручной синхронизации")));
                if (toggle != null) break;
                await Task.Delay(25);
            }
            if (toggle == null) throw new InvalidOperationException("Plan confirmation toggle did not become visible after expanding settings.");
            Require(toggle.IsChecked == false, "Manual plan setting is checked by default");
            toggle.IsChecked = true;
            await store.FlushAsync();
            settings.Close();

            await model.RunSelectionAsync();
            Require(!model.HasResult && dialogs == 2 && sawApplyIcon && await File.ReadAllTextAsync(copied) == "updates",
                "Enabled manual confirmation did not show an accessible apply action or cancellation wrote to the destination");
        }
        finally { timer.Stop(); }
        Console.WriteLine("PASS manual updates and mirror without confirmation, explicit compare, opt-in confirmation and accessible plan icon");

        await store.UpdateAsync(s => s with { ShowPlanBeforeSync = false });
        var sourceFile = Path.Combine(updates.Source, "report.txt");
        var destinationFile = Path.Combine(updates.Destination, "report.txt");
        var directionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        var takeDestination = true;
        var directionDialogs = 0;
        var showedPaths = true;
        directionTimer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<DirectionWindow>().FirstOrDefault(w => w.IsVisible && w.IsLoaded);
            if (dialog == null) return;
            directionDialogs++;
            var labels = Program.Children<TextBlock>(dialog).Select(label => label.Text).ToArray();
            showedPaths &= labels.Contains(updates.Source) && labels.Contains(updates.Destination) &&
                labels.Contains(Localizer.T("Изменилась папка B"));
            var caption = Localizer.T(takeDestination ? "Копировать из B · B → A" : "Копировать из A · A → B");
            var choice = Program.Children<Button>(dialog).SingleOrDefault(button => AutomationProperties.GetName(button) == caption);
            if (choice == null) dialog.DialogResult = false;
            else choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        directionTimer.Start();
        try
        {
            await File.WriteAllTextAsync(destinationFile, "saved on B");
            Require(await model.RunPair!(model.Pairs[0], true) && await File.ReadAllTextAsync(sourceFile) == "saved on B",
                "Choosing B did not copy the changed destination file back to A");
            takeDestination = false;
            await File.WriteAllTextAsync(destinationFile, "different save on B");
            Require(await model.RunPair!(model.Pairs[0], true) && await File.ReadAllTextAsync(destinationFile) == "saved on B",
                "Choosing A did not overwrite B with the approved source file");
            Require(directionDialogs == 2 && showedPaths, "Direction prompts did not identify both actual folders and the changed side");
        }
        finally { directionTimer.Stop(); }
        Console.WriteLine("PASS destination-change dialog shows both local paths and both directions copy the chosen version");

        await File.WriteAllTextAsync(obsolete, "Keep until explicitly approved");
        var deletePlan = await new ComparisonService().CompareAsync(new SyncRequest(mirror.Id, mirror.Source, mirror.Destination, Sinh.Core.SyncMode.Mirror, true));
        Require(deletePlan.Deletes == 1, "The fixture did not produce the expected deletion");
        var confirmation = new PlanWindow(deletePlan, true);
        var checkedConfirmation = false;
        confirmation.ContentRendered += (_, _) =>
        {
            try
            {
                var apply = Program.Children<Button>(confirmation).Single(b => AutomationProperties.GetName(b) == Localizer.T("Применить с удалениями"));
                var cancel = Program.Children<Button>(confirmation).Single(b => b.IsCancel);
                checkedConfirmation = !apply.IsDefault && ReferenceEquals(FocusManager.GetFocusedElement(confirmation), cancel) &&
                    Program.Children<TextBlock>(confirmation).Any(text => text.Text == Localizer.Format("ConfirmPlanDeletions", 1));
                Program.Capture(confirmation, "plan-with-deletions");
            }
            finally { confirmation.DialogResult = false; }
        };
        using var confirmationTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var approved = CancelableDialog.Show(confirmation, Application.Current.MainWindow, confirmationTimeout.Token);
        Require(checkedConfirmation && approved != true && File.Exists(obsolete), "A deletion plan lacked an explicit warning or safe initial focus");
        Console.WriteLine("PASS deletion plans put initial focus on Cancel and require explicit apply");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
