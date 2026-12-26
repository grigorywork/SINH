using System.IO;
using System.Runtime.InteropServices;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;
using SyncMode = Sinh.Core.SyncMode;

internal static class BackgroundChecks
{
    internal static async Task RunAsync(string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "background")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(source, "service")).FullName;
        using var store = new SettingsStore(Path.Combine(root, "settings.json"));
        var pair = new FolderPair { Source = source, Destination = destination, ApprovedRoots = "approved", Exclusions = ["ignored"] };
        await store.UpdateAsync(s => s with { Pairs = [pair], ScanMinutes = 1440 });
        var clock = new TestClock();
        int calls = 0;
        using var scheduler = new BackgroundScheduler(store, _ => { calls++; return Task.FromResult(SyncRunResult.Completed); }, () => false, clock, data);
        Require(!clock.Timer.IsArmed, "Manual-only profile kept the background timer running");
        await scheduler.PollAsync();
        Require(calls == 0, "Manual-only profile triggered a scan");

        pair = pair with { AutoOnConnect = true };
        await store.UpdateAsync(s => s with { Pairs = [pair] });
        Require(clock.Timer.IsArmed, "Enabling automation did not arm the timer");
        clock.BeforeNextRead = () => store.UpdateAsync(s => s with { Pairs = [pair with { AutoOnConnect = false }] }).GetAwaiter().GetResult();
        await scheduler.PollAsync();
        Require(calls == 0, "Automation disabled during a probe still triggered a scan");
        await scheduler.PollAsync();
        Require(!clock.Timer.IsArmed, "Disabling automation left the timer armed");
        await store.UpdateAsync(s => s with { Pairs = [pair] });
        await scheduler.PollAsync();
        Require(calls == 1, "Connect-only profile did not synchronize on connection");
        clock.Advance(TimeSpan.FromDays(2));
        await scheduler.PollAsync();
        Require(calls == 1, "Connect-only profile did an unscheduled scan while still connected");

        Directory.Delete(destination);
        scheduler.RequestProbe();
        await scheduler.PollAsync();
        Directory.CreateDirectory(destination);
        scheduler.RequestProbe();
        await scheduler.PollAsync();
        Require(calls == 2, "Connect-only profile missed reconnection");

        pair = pair with { AutoOnConnect = false, WatchChanges = true, IncludedExtensions = [".xlsx"] };
        await store.UpdateAsync(s => s with { Pairs = [pair] });
        clock.Advance(TimeSpan.FromSeconds(5));
        await scheduler.PollAsync();

        Directory.CreateDirectory(Path.Combine(source, "ignored"));
        await File.WriteAllTextAsync(Path.Combine(source, "ignored", "result.txt"), "excluded");
        await File.WriteAllTextAsync(Path.Combine(data, "state.json"), "service data");
        await File.WriteAllTextAsync(Path.Combine(source, "outside-scope.txt"), "not an Excel file");
        await File.WriteAllTextAsync(Path.Combine(destination, ".sinh-" + Guid.NewGuid().ToString("N") + ".tmp"), "own temporary file");
        await Task.Delay(250);
        clock.Advance(TimeSpan.FromSeconds(35));
        await scheduler.PollAsync();
        Require(calls == 2, "Ignored path, file type or application writes triggered a background scan");

        var saved = Path.Combine(source, "saved.xlsx");
        await File.WriteAllTextAsync(saved, "saved");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (calls == 2)
        {
            await Task.Delay(30, timeout.Token);
            clock.Advance(TimeSpan.FromSeconds(4));
            await scheduler.PollAsync();
        }
        Require(calls == 3, "An actual edit was not coalesced into one synchronization");
        clock.Advance(TimeSpan.FromSeconds(40));
        await scheduler.PollAsync();
        Require(calls == 3, "Idle watched profile immediately rescanned");
        clock.Advance(TimeSpan.FromDays(1));
        await scheduler.PollAsync();
        Require(calls == 4, "Watcher lost its periodic control scan");

        await store.UpdateAsync(s => s with { Pairs = [pair with { Paused = true }] });
        await scheduler.PollAsync();
        Require(!clock.Timer.IsArmed, "Pausing all pairs left the timer armed");
        await VerifyWakeupsAsync(store, pair, data);
        await VerifyUsbArrivalReadinessAsync(root);
        await VerifyIndependentRetriesAsync(root);
        await VerifyLockedAutomaticResultAsync(root);
        await VerifyCalendarAsync(root);
        await VerifyTrayEjectionGuardAsync(root);
        await VerifyOfficeEventsAsync(root);
        await VerifyConfigurationBackupsAsync(root);
        await VerifyUnchangedRunAsync(root, source, destination, saved);
        Console.WriteLine("PASS idle scheduler, USB reconnect, watcher debounce, exclusions, file types and control scan; unchanged run leaves state and journal alone");
    }

    private static async Task VerifyCalendarAsync(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "calendar"));
        using var store = new SettingsStore(Path.Combine(folder.FullName, "settings.json"));
        var clock = new TestClock();
        var utc = clock.GetUtcNow();
        var zone = clock.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTime(utc, zone).DateTime.AddMinutes(10);
        var calendar = CalendarSyncSchedule.Create(CalendarFrequency.Daily, TimeOnly.FromDateTime(local), local.DayOfWeek, utc, zone);
        var pair = new FolderPair
        {
            Source = folder.CreateSubdirectory("A").FullName, Destination = folder.CreateSubdirectory("B").FullName,
            Calendar = calendar, ApprovedRoots = "approved"
        };
        await store.UpdateAsync(settings => settings with { Pairs = [pair] });
        int calls = 0;
        using var scheduler = new BackgroundScheduler(store, _ =>
        {
            calls++;
            return Task.FromResult(SyncRunResult.Completed);
        }, () => false, clock, folder.FullName);
        var slot = calendar.NextSlot(utc, zone, null);
        var until = slot.At - utc;
        Require(clock.FireTimers(until - TimeSpan.FromSeconds(1)) == 1 && calls == 0,
            "A calendar-only pair woke repeatedly or ran before its local time");
        clock.Advance(TimeSpan.FromSeconds(1));
        await scheduler.PollAsync();
        Require(calls == 1 && store.Current.Pairs.Single().LastCalendarDay == slot.Day,
            "Scheduled comparison did not record its date even when the comparison had no files");
        clock.StepUtc(TimeSpan.FromMinutes(-5));
        await scheduler.PollAsync();
        clock.StepUtc(TimeSpan.FromMinutes(5));
        await scheduler.PollAsync();
        Require(calls == 1, "A backward clock change repeated a handled calendar slot");

        var earlierClock = new TestClock();
        earlierClock.StepUtc(TimeSpan.FromDays(-120));
        using var earlierScheduler = new BackgroundScheduler(store, _ =>
        {
            calls++;
            return Task.FromResult(SyncRunResult.Completed);
        }, () => false, earlierClock, folder.FullName);
        Require(earlierClock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && calls == 1 &&
            earlierClock.Timer.DueAt - earlierClock.GetTimestamp() <= TimeSpan.FromDays(30).Ticks,
            "A large clock correction exceeded the system timer range or replayed a handled calendar slot");
        Console.WriteLine("PASS calendar-only scheduling records one outcome per date and bounds the timer after a large clock correction");
    }

    private static void VerifyTransferPreparation()
    {
        var old = new Entry("old", false, 1, "hash", DateTime.UnixEpoch);
        var directory = old with { Directory = true };
        Operation[] operations = [
            new(OperationKind.CreateDirectory, "A", "dir", null, directory),
            new(OperationKind.CopyFile, "a", "new", null, old),
            new(OperationKind.CopyFile, "B", "old", old, old),
            new(OperationKind.DeleteFile, "b", "extra", old, null),
            new(OperationKind.DeleteDirectory, "B", "empty", directory, null)
        ];
        int reads = 0;
        WindowsVolumes.Limits Read(string root)
        {
            reads++;
            return root == "A" ? new(100, 255, false) : new(200, 80, true);
        }
        var result = TransferPreparation.Analyze(operations, Read, default);
        Require(reads == 2 && result == new TransferPreparation(1, 1, 2, true, 100, 80, true),
            "Mixed plan did not preserve root limits, history or counts");
        Require(TransferPreparation.Analyze([], Read, default) ==
            new TransferPreparation(0, 0, 0, false, long.MaxValue, int.MaxValue, false) && reads == 2,
            "An empty plan queried a volume or applied a limit");
        using var cancel = new CancellationTokenSource();
        try
        {
            TransferPreparation.Analyze(operations, root => { cancel.Cancel(); return Read(root); }, cancel.Token);
            throw new InvalidOperationException("Preparation ignored cancellation");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Require(reads == 3, "Preparation kept probing volumes after cancellation");
        Console.WriteLine("PASS transfer preparation counts mixed operations, checks each root once and honours cancellation");
    }

    private static async Task VerifyTrayEjectionGuardAsync(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "tray-eject"));
        var pair = new FolderPair
        {
            Source = folder.CreateSubdirectory("A").FullName, Destination = folder.CreateSubdirectory("B").FullName,
            WatchChanges = true, ApprovedRoots = "approved"
        };
        using var store = new SettingsStore(Path.Combine(folder.FullName, "settings.json"));
        await store.UpdateAsync(settings => settings with { Pairs = [pair] });
        using var model = new MainViewModel(store);
        model.Busy = true;
        VerifyTransferPreparation();
        model.BeginTransfer(4, 3);
        model.ReportProgress(new("Копирование", "a.txt", 1024, 1024));
        Require(model.PendingFiles == 3, "Byte progress changed pending copies");
        model.ReportProgress(new("Применение", "b.txt", 3, 4) { CompletedCopies = 2 });
        model.ReportProgress(new("Применение", "a.txt", 2, 4) { CompletedCopies = 1 });
        Require(model.PendingFiles == 1 && model.WritingFiles && !model.CanEditPairOptions &&
            TrayService.ActivityText(model).Contains("1", StringComparison.Ordinal), "Tray did not distinguish file writes and block removal");
        model.EndTransfer();
        Require(model.PendingFiles == 0 && !model.WritingFiles, "Stopped transfer retained pending files");
        model.BeginTransfer(1, 0);
        Require(model.WritingFiles && model.PendingFiles == 0, "Deletion-only plan did not guard ejection");
        model.EndTransfer();
        model.Busy = false;
        var calls = 0;
        using var scheduler = new BackgroundScheduler(store, _ =>
        {
            calls++;
            return Task.FromResult(SyncRunResult.Completed);
        }, () => model.Busy || model.DialogOpen, new TestClock(), folder.FullName);
        await model.RunPairOptionAsync(async () =>
        {
            Require(!model.CanEditPairOptions, "USB removal did not block a second command");
            var confirmed = await scheduler.EjectWithWatchersReleasedAsync([Path.GetPathRoot(pair.Destination)!], async () =>
            {
                await scheduler.PollAsync();
                return false;
            });
            Require(!confirmed && calls == 0, "A new automatic operation started during the Windows removal request");
        });
        await scheduler.PollAsync();
        Require(calls == 1 && model.CanEditPairOptions, "Automatic runs did not resume after an unconfirmed eject");

        await store.UpdateAsync(settings => settings with { Pairs = [pair with { WatchChanges = false, AutoOnConnect = true }] });
        await scheduler.PollAsync();
        var drive = Path.GetPathRoot(pair.Destination)!;
        await scheduler.EjectWithWatchersReleasedAsync([drive], () => Task.FromResult(false));
        await scheduler.PollAsync();
        Require(calls == 1, "An unconfirmed eject was incorrectly treated as a reconnection");
        // The temporary folders stay visible to simulate a return at the same letter before the next probe.
        await scheduler.EjectWithWatchersReleasedAsync([drive], () => Task.FromResult(true));
        await scheduler.PollAsync();
        Require(calls == 2, "A confirmed eject hid a same-letter reconnection for a pair without watchers");
        Console.WriteLine("PASS tray queue counts files, blocks starts during eject, and detects a same-letter return after confirmation");
    }

    private static async Task VerifyWakeupsAsync(SettingsStore store, FolderPair pair, string data)
    {
        var target = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(pair.Destination)!, "timer-target")).FullName;
        pair = pair with { Destination = target };
        await store.UpdateAsync(s => s with { Pairs = [pair with { WatchChanges = false, AutoOnConnect = true }] });
        var clock = new TestClock();
        var onBattery = false;
        using var power = new WindowsPower(() => onBattery);
        var calls = 0;
        using var scheduler = new BackgroundScheduler(store, _ => { calls++; return Task.FromResult(SyncRunResult.Completed); }, () => false, clock, data, power);
        var duration = TimeSpan.FromMinutes(10);
        var pluggedIn = clock.FireTimers(duration);
        onBattery = true;
        power.Refresh();
        var battery = clock.FireTimers(duration);
        Require(pluggedIn == 20 && battery == 10 && calls == 1, $"Unexpected idle wakeups: AC={pluggedIn}, battery={battery}, copies={calls}");
        var due = clock.Timer.DueAt;
        await store.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = Theme.WarmLight } });
        Require(clock.Timer.DueAt == due && calls == 1, "Appearance change woke the background scheduler");

        Directory.Delete(pair.Destination);
        Require(clock.FireTimers(TimeSpan.FromSeconds(60)) == 1 && calls == 1, "Timed fallback missed unplugged destination");
        Directory.CreateDirectory(pair.Destination);
        using var nativeDeviceWindow = new DeviceChangeWindow(scheduler.RequestDeviceProbe);
        SendMessage(nativeDeviceWindow.Handle, 0x0219, (nint)7, 0);
        Require(clock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && calls == 2, "Device notification did not expedite the next probe");
        await store.UpdateAsync(s => s with { Pairs = [pair with { WatchChanges = false, IntervalMinutes = 15 }] });
        Require(clock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && clock.FireTimers(TimeSpan.FromMinutes(10)) == 0,
            "Scheduled-only profile woke before its deadline");
        Require(clock.FireTimers(TimeSpan.FromMinutes(5)) == 1 && calls == 3, "Scheduled-only profile missed its deadline");
        clock.StepUtc(TimeSpan.FromMinutes(20));
        power.RefreshAfterResume();
        Require(clock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && calls == 3, "Resume with unchanged power did not reevaluate a future deadline");
        clock.StepUtc(TimeSpan.FromMinutes(-40));
        Require(clock.FireTimers(TimeSpan.FromMinutes(15)) == 1 && calls == 4, "A backward UTC change delayed the elapsed schedule");
        Console.WriteLine($"PASS idle schedule: {pluggedIn} AC and {battery} battery timer callbacks per simulated 10 min; one initial sync; settings and deadline isolation");
    }

    private static async Task VerifyIndependentRetriesAsync(string root)
    {
        foreach (var result in new[] { SyncRunResult.Deferred, SyncRunResult.Failed, SyncRunResult.Skipped })
        {
            var fixture = Directory.CreateDirectory(Path.Combine(root, "repeat-" + result));
            FolderPair Pair(string name) => new()
            {
                Source = fixture.CreateSubdirectory(name + "-A").FullName,
                Destination = fixture.CreateSubdirectory(name + "-B").FullName,
                WatchChanges = true,
                ApprovedRoots = "approved"
            };
            var first = Pair("error");
            var second = Pair("healthy");
            using var store = new SettingsStore(Path.Combine(fixture.FullName, "settings.json"));
            await store.UpdateAsync(settings => settings with { Pairs = [first, second], ScanMinutes = 1440 });
            var calls = new List<Guid>();
            var clock = new TestClock();
            using var scheduler = new BackgroundScheduler(store, pair =>
            {
                calls.Add(pair.Id);
                return Task.FromResult(pair.Id == first.Id ? result : SyncRunResult.Completed);
            }, () => false, clock, fixture.FullName);
            var wakeups = clock.FireTimers(TimeSpan.FromMinutes(2));
            var failed = calls.Count(id => id == first.Id);
            var healthy = calls.Count(id => id == second.Id);
            var expectedAttempts = result == SyncRunResult.Skipped ? 1 : 3;
            Require(failed == expectedAttempts && healthy == 1 && wakeups == 4,
                $"A {result} pair caused {failed} attempts, {healthy} healthy attempts and {wakeups} timer callbacks");
            Require(calls.IndexOf(second.Id) == 1, "A healthy pair waited behind the failing pair");

            clock.FireTimers(TimeSpan.FromSeconds(1));
            // A write in the watched folder can raise Created and then Changed on either
            // side of a simulated time jump. Move a closed file in from the same volume
            // so this test measures one notification. Direct writes are covered in RunAsync.
            var staged = Path.Combine(fixture.FullName, "staged.xlsx");
            await File.WriteAllTextAsync(staged, "new");
            File.Move(staged, Path.Combine(second.Source, "real-save.xlsx"));
            await WaitForAsync(() => clock.Timer.DueAt <= clock.GetTimestamp() + TimeSpan.FromSeconds(3).Ticks);
            Require(clock.FireTimers(TimeSpan.FromMilliseconds(2999)) == 0 && calls.Count == expectedAttempts + 1,
                $"A save ran before the quiet period ended for {result}");
            var fired = clock.FireTimers(TimeSpan.FromMilliseconds(1));
            var healthyAfterSave = calls.Count(id => id == second.Id);
            var otherAfterSave = calls.Count(id => id == first.Id);
            Require(fired == 1 && healthyAfterSave == 2 && otherAfterSave == expectedAttempts,
                $"After save for {result}: timers={fired}, healthy={healthyAfterSave}/2, other={otherAfterSave}/{expectedAttempts}");
            clock.FireTimers(TimeSpan.FromSeconds(31));
            Require(calls.Count == expectedAttempts + 2, $"Unexpected repeat after save for {result}");
            Console.WriteLine($"PASS {result} automatic pair: {failed} attempts, {healthy} healthy pair attempts, {wakeups} timer callbacks in two simulated minutes; subsequent healthy save runs promptly");
        }
    }

    private static async Task VerifyLockedAutomaticResultAsync(string root)
    {
        var fixture = Directory.CreateDirectory(Path.Combine(root, "locked-office"));
        var source = fixture.CreateSubdirectory("from").FullName;
        var destination = fixture.CreateSubdirectory("to").FullName;
        var filename = Path.Combine(source, "report.xlsx");
        await File.WriteAllTextAsync(filename, "last saved version");
        var state = new StateStore(Path.Combine(fixture.FullName, "state"));
        var pair = new FolderPair { Source = source, Destination = destination, WatchChanges = true };
        var request = new SyncRequest(pair.Id, PathRules.StableRoot(source), PathRules.StableRoot(destination));
        using var store = new SettingsStore(Path.Combine(fixture.FullName, "settings.json"));
        await store.UpdateAsync(settings => settings with { ShowSyncSummary = true, Pairs = [pair with { ApprovedRoots = SyncPlanner.Fingerprint(request) }] });
        using var model = new MainViewModel(store);
        using var coordinator = new SyncCoordinator(model, state);

        using (var exclusive = new FileStream(filename, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var outcome = await coordinator.RunAutomaticAsync(store.Current.Pairs.Single());
            Require(outcome == SyncRunResult.Failed && model.Pairs.Single().Status == Localizer.T("Ошибка") &&
                !File.Exists(Path.Combine(destination, "report.xlsx")) && await state.LoadAsync(pair.Id) == null,
                "A real locked-file error did not reach the scheduler as a failed outcome");
        }
        Require(await coordinator.RunAutomaticAsync(store.Current.Pairs.Single()) == SyncRunResult.Completed &&
            model.ShowList && model.Receipts.Count == 0 && await File.ReadAllTextAsync(Path.Combine(destination, "report.xlsx")) == "last saved version",
            "Automatic synchronization did not recover after releasing the exclusive Windows file handle");
        await store.UpdateAsync(settings => settings with { Pairs = [settings.Pairs.Single() with { ApprovedRoots = "old approval" }] });
        Require(await coordinator.RunAutomaticAsync(store.Current.Pairs.Single()) == SyncRunResult.Skipped,
            "A pair waiting for manual confirmation was treated as a transfer failure");
        Console.WriteLine("PASS exclusive Windows file lock reaches the scheduler as a failure, then copies the last saved version after unlock");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint parameter, nint data);

    private static async Task VerifyUsbArrivalReadinessAsync(string root)
    {
        var fixture = Directory.CreateDirectory(Path.Combine(root, "usb-arrival")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(fixture, "source")).FullName;
        var destination = Path.Combine(fixture, "destination");
        var (volume, relativePath) = WindowsVolumes.BindLocal(destination)
            ?? throw new InvalidOperationException("The Windows fixture has no local volume ID");
        var pair = new FolderPair
        {
            Source = source,
            Destination = destination,
            UsbId = volume,
            UsbRelativePath = relativePath,
            AutoOnConnect = true,
            ApprovedRoots = "approved"
        };
        var missingDrive = pair with { Id = Guid.NewGuid(), UsbId = Guid.NewGuid() };
        var paused = pair with { Id = Guid.NewGuid(), Paused = true };
        var unapproved = pair with { Id = Guid.NewGuid(), ApprovedRoots = null };
        using var store = new SettingsStore(Path.Combine(fixture, "settings.json"));
        await store.UpdateAsync(s => s with { Pairs = [pair, missingDrive, paused, unapproved] });
        var calls = new List<Guid>();
        var nextResult = SyncRunResult.Completed;
        var clock = new TestClock();
        using var scheduler = new BackgroundScheduler(store, scheduled =>
        {
            calls.Add(scheduled.Id);
            return Task.FromResult(nextResult);
        }, () => false, clock, fixture);
        using var listener = new DeviceChangeWindow(scheduler.RequestDeviceProbe);

        clock.FireTimers(TimeSpan.FromMilliseconds(250));
        SendMessage(listener.Handle, 0x0219, (nint)0x8000, 0);
        Require(clock.FireTimers(TimeSpan.FromMilliseconds(250)) == 1 && calls.Count == 0,
            "The scheduler ran before the destination was accessible");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Directory.CreateDirectory(destination);
        Require(clock.FireTimers(TimeSpan.FromMilliseconds(400)) == 1 && calls.SequenceEqual([pair.Id]),
            "An early USB arrival did not start after readiness without a second notice");

        SendMessage(listener.Handle, 0x0219, (nint)0x8000, 0);
        SendMessage(listener.Handle, 0x0219, (nint)0x8000, 0);
        var wakeups = clock.FireTimers(TimeSpan.FromSeconds(10));
        Require(wakeups is > 1 and <= 18 && calls.SequenceEqual([pair.Id]) &&
            clock.FireTimers(TimeSpan.FromSeconds(20)) == 0,
            "Duplicate arrival or a different volume started work or kept the rapid probe active");

        Directory.Delete(destination);
        SendMessage(listener.Handle, 0x0219, (nint)0x8004, 0);
        clock.FireTimers(TimeSpan.FromMilliseconds(250));
        Directory.CreateDirectory(destination);
        SendMessage(listener.Handle, 0x0219, (nint)0x8000, 0);
        Require(clock.FireTimers(TimeSpan.FromMilliseconds(249)) == 0 &&
            clock.FireTimers(TimeSpan.FromMilliseconds(1)) == 1 && calls.SequenceEqual([pair.Id, pair.Id]),
            "A ready USB reconnection did not start at the first probe");

        nextResult = SyncRunResult.Failed;
        Directory.Delete(destination);
        SendMessage(listener.Handle, 0x0219, (nint)0x8004, 0);
        clock.FireTimers(TimeSpan.FromMilliseconds(250));
        Directory.CreateDirectory(destination);
        SendMessage(listener.Handle, 0x0219, (nint)0x8000, 0);
        clock.FireTimers(TimeSpan.FromMilliseconds(250));
        Require(calls.Count == 3, "The reconnect failure scenario did not reach the coordinator");
        nextResult = SyncRunResult.Completed;
        Directory.Delete(destination);
        SendMessage(listener.Handle, 0x0219, (nint)0x8004, 0);
        clock.FireTimers(TimeSpan.FromMilliseconds(250));
        Directory.CreateDirectory(destination);
        SendMessage(listener.Handle, 0x0219, (nint)0x8000, 0);
        Require(clock.FireTimers(TimeSpan.FromMilliseconds(250)) == 1 && calls.Count == 4,
            "A genuine reconnection waited through the previous failure's retry delay");
        Console.WriteLine("PASS native USB notifications: early arrival retries within 500 ms, ready arrival starts at 250 ms, no duplicate or wrong volume, and bounded wakeups");
    }

    private static async Task VerifyOfficeEventsAsync(string root)
    {
        foreach (var filtered in new[] { false, true })
        {
            var fixture = Directory.CreateDirectory(Path.Combine(root, "office-" + filtered)).FullName;
            var source = Directory.CreateDirectory(Path.Combine(fixture, "A")).FullName;
            var destination = Directory.CreateDirectory(Path.Combine(fixture, "B")).FullName;
            using var store = new SettingsStore(Path.Combine(fixture, "settings.json"));
            await store.UpdateAsync(s => s with
            {
                Pairs = [new() { Source = source, Destination = destination, ApprovedRoots = "approved", WatchChanges = true,
                    IncludedExtensions = filtered ? [".xlsx"] : [] }],
                ScanMinutes = 1440
            });
            var clock = new TestClock();
            var calls = 0;
            using var scheduler = new BackgroundScheduler(store, _ => { calls++; return Task.FromResult(SyncRunResult.Completed); }, () => false, clock, fixture);
            clock.FireTimers(TimeSpan.FromSeconds(35));
            Require(calls == 1, "Office fixture missed its initial comparison");
            var lockFile = Path.Combine(source, "~$report.xlsx");
            await File.WriteAllTextAsync(lockFile, "Office lock");
            File.Delete(lockFile);
            await Task.Delay(200);
            Require(clock.FireTimers(TimeSpan.FromSeconds(5)) == 0 && calls == 1, "Office lock file woke the scheduler");

            clock.StepUtc(TimeSpan.FromMinutes(-20));
            var staged = Path.Combine(source, "staged.tmp");
            await File.WriteAllTextAsync(staged, "saved content");
            File.Move(staged, Path.Combine(source, "report.xlsx"));
            await WaitForAsync(() => clock.Timer.DueAt <= clock.GetTimestamp() + TimeSpan.FromSeconds(3).Ticks);
            await Task.Delay(120);
            Require(clock.FireTimers(TimeSpan.FromSeconds(3)) == 1 && calls == 2, "Saved rename was ignored or delayed after an adjustment of UTC");

            var directory = Path.Combine(source, "~$valid.xlsx");
            Directory.CreateDirectory(directory);
            await Task.Delay(200);
            Require(clock.FireTimers(TimeSpan.FromSeconds(29)) == 0 && calls == 2, "A save during cooldown caused an early timer callback");
            Require(clock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && calls == 3, "Office-style directory was ignored during creation");
            Directory.Delete(directory);
            await Task.Delay(200);
            Require(clock.FireTimers(TimeSpan.FromSeconds(30)) == 1 && calls == 4, "Office-style directory was ignored during removal");
        }
        Console.WriteLine("PASS native Office-lock suppression, normal saved rename and folder events with or without an extension filter");
    }

    private static async Task VerifyConfigurationBackupsAsync(string root)
    {
        var fixture = Directory.CreateDirectory(Path.Combine(root, "backup-worker")).FullName;
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "backups")).FullName;
        var clock = new TestClock();
        var existing = Path.Combine(directory, "settings-existing.json");
        File.WriteAllText(existing, "{}");
        File.SetLastWriteTimeUtc(existing, clock.GetUtcNow().UtcDateTime.AddHours(-12));
        using var store = new SettingsStore(Path.Combine(fixture, "settings.json"));
        using var worker = new ConfigurationBackups(store, clock: clock, backupDirectory: directory);
        await Task.Delay(100);
        Require(!clock.Timer.IsArmed, "Disabled backups armed a timer");
        await store.UpdateAsync(s => s with { ConfigurationBackupDays = 1 });
        await WaitForAsync(() => clock.Timer.IsArmed);
        Require(clock.Timer.DueAt - clock.GetTimestamp() == TimeSpan.FromHours(12).Ticks, "Backup worker did not schedule the next actual deadline");
        Require(clock.FireTimers(TimeSpan.FromHours(11)) == 0 && Directory.GetFiles(directory).Length == 1, "Backup worker polled before the deadline");
        Require(clock.FireTimers(TimeSpan.FromHours(1)) == 1, "Backup deadline did not wake the worker");
        await WaitForAsync(() => Directory.GetFiles(directory, "*.json").Length == 2 && clock.Timer.IsArmed);
        await store.UpdateAsync(s => s with { ConfigurationBackupDays = 0 });
        await WaitForAsync(() => !clock.Timer.IsArmed);
        Require(clock.FireTimers(TimeSpan.FromHours(1)) == 0, "Disabling backups left a timer");
        Console.WriteLine("PASS automatic backups sleep when disabled and schedule one actual backup deadline");
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(25, deadline.Token);
    }

    private static async Task VerifyUnchangedRunAsync(string root, string source, string destination, string saved)
    {
        var statePath = Path.Combine(root, "sync-state");
        var stateStore = new StateStore(statePath);
        var target = Path.Combine(destination, Path.GetFileName(saved));
        File.Copy(saved, target);
        var pair = new FolderPair
        {
            Source = source, Destination = destination, Mode = Sinh.Settings.SyncMode.Mirror, AllowDeletes = true, WatchChanges = true,
            Exclusions = ["ignored", "service"], IncludedExtensions = [".xlsx"]
        };
        var request = new SyncRequest(pair.Id, PathRules.StableRoot(source), PathRules.StableRoot(destination), SyncMode.Mirror, true,
            pair.Exclusions.ToArray(), IncludedExtensions: pair.IncludedExtensions.ToArray());
        var plan = await new ComparisonService().CompareAsync(request);
        var confirmed = DateTimeOffset.UtcNow.AddMinutes(-3);
        await stateStore.SaveAsync(pair.Id, new(SyncPlanner.Fingerprint(request.ReverseDirection()), plan.Destination, plan.Source, confirmed));
        using var store = new SettingsStore(Path.Combine(root, "coordinator.json"));
        await store.UpdateAsync(s => s with { Pairs = [pair with { ApprovedRoots = plan.Fingerprint, LastSuccess = confirmed }] });
        using var model = new MainViewModel(store);
        using var coordinator = new SyncCoordinator(model, stateStore);
        Require(await coordinator.RunAutomaticAsync(store.Current.Pairs.Single()) == SyncRunResult.Completed, "Valid queued pair was refused");
        Require(model.Status == Localizer.T("Изменений нет.") && !Directory.Exists(Path.Combine(statePath, "journal")) &&
            store.Current.Pairs.Single().LastSuccess == confirmed && (await stateStore.LoadAsync(pair.Id))?.ConfirmedAt == confirmed,
            "An unchanged automatic comparison applied a plan or rewrote its baseline");

        var time = File.GetLastWriteTimeUtc(saved);
        await File.WriteAllTextAsync(saved, "edits");
        File.SetLastWriteTimeUtc(saved, time);
        var queued = store.Current.Pairs.Single();
        await store.UpdateAsync(s => s with { Pairs = [queued with { WatchChanges = false }] });
        Require(await coordinator.RunAutomaticAsync(queued) == SyncRunResult.Deferred && await File.ReadAllTextAsync(target) == "saved",
            "The dispatcher started an automatic copy from an outdated configuration");
        await store.UpdateAsync(s => s with { Pairs = [queued] });
        Require(await coordinator.RunAutomaticAsync(store.Current.Pairs.Single()) == SyncRunResult.Completed, "Re-enabling automation did not admit the current profile");
        Require(await File.ReadAllTextAsync(target) == "edits" && store.Current.Pairs.Single().LastSuccess > confirmed,
            "A real same-size/time edit was mistaken for a no-op");
        Require((await stateStore.LoadAsync(pair.Id))?.Fingerprint == plan.Fingerprint,
            "The updated baseline did not preserve the approved orientation");
        var transfer = await coordinator.LoadTransferAsync(pair.Id);
        var mirror = await coordinator.LoadMirrorAsync(pair.Id);
        Require(transfer?.Files.SequenceEqual([new("saved.xlsx", true, false)]) == true &&
            mirror != null && mirror.RunId == (await stateStore.LoadAsync(pair.Id))?.RunId,
            "The confirmed mirror did not expose its transfer list and recovery run");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class TestClock : TimeProvider
    {
        private long ticks = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        private long utcOffset;
        internal ManualTimer Timer { get; }
        internal TestClock() => Timer = new(this);
        internal Action? BeforeNextRead { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks) + Interlocked.Read(ref utcOffset), TimeSpan.Zero);
        public override long GetTimestamp()
        {
            var callback = BeforeNextRead;
            BeforeNextRead = null;
            callback?.Invoke();
            return Interlocked.Read(ref ticks);
        }
        internal void StepUtc(TimeSpan by) => Interlocked.Add(ref utcOffset, by.Ticks);
        internal void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);
        internal int FireTimers(TimeSpan duration)
        {
            var end = GetTimestamp() + duration.Ticks;
            var count = 0;
            while (Timer.DueAt <= end)
            {
                Interlocked.Exchange(ref ticks, Timer.DueAt);
                Timer.Fire();
                if (++count > 300) throw new InvalidOperationException("Background timer repeatedly woke in a short interval");
            }
            Interlocked.Exchange(ref ticks, end);
            return count;
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timer.Callback = () => callback(state);
            Timer.Change(dueTime, period);
            return Timer;
        }
    }

    private sealed class ManualTimer(TestClock clock) : ITimer
    {
        private long dueAt = long.MaxValue;
        internal long DueAt => Interlocked.Read(ref dueAt);
        internal bool IsArmed => DueAt != long.MaxValue;
        internal Action? Callback { get; set; }
        internal void Fire() { Interlocked.Exchange(ref dueAt, long.MaxValue); Callback?.Invoke(); }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Require(period == Timeout.InfiniteTimeSpan, "Background scheduler used a repeating timer");
            Interlocked.Exchange(ref dueAt, dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + dueTime.Ticks);
            return true;
        }
        public void Dispose() => Interlocked.Exchange(ref dueAt, long.MaxValue);
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
