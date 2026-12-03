using System.IO;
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
        using var scheduler = new BackgroundScheduler(store, _ => { calls++; return Task.FromResult(true); }, () => false, clock, data);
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
        await VerifyUnchangedRunAsync(root, source, destination, saved);
        Console.WriteLine("PASS idle scheduler, USB reconnect, watcher debounce, exclusions, file types and control scan; unchanged run leaves state and journal alone");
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
        using var scheduler = new BackgroundScheduler(store, _ => { calls++; return Task.FromResult(true); }, () => false, clock, data, power);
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
        using (var notifications = new DeviceNotificationAudit(scheduler.RequestProbe))
        {
            notifications.DeliverSimulatedChange();
            Require(clock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && calls == 2,
                "The hidden Win32 listener did not expedite the next probe");
        }
        Console.WriteLine("PASS a simulated native device message reached the scheduler via a hidden Win32 window without creating a WPF handle");
        await store.UpdateAsync(s => s with { Pairs = [pair with { WatchChanges = false, IntervalMinutes = 15 }] });
        Require(clock.FireTimers(TimeSpan.FromSeconds(1)) == 1 && clock.FireTimers(TimeSpan.FromMinutes(10)) == 0,
            "Scheduled-only profile woke before its deadline");
        Require(clock.FireTimers(TimeSpan.FromMinutes(5)) == 1 && calls == 3, "Scheduled-only profile missed its deadline");
        Console.WriteLine($"PASS idle schedule: {pluggedIn} AC and {battery} battery timer callbacks per simulated 10 min; one initial sync; settings and deadline isolation");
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
        Require(await coordinator.RunAutomaticAsync(store.Current.Pairs.Single()), "Valid queued pair was refused");
        Require(model.Status == Localizer.T("Изменений нет.") && !Directory.Exists(Path.Combine(statePath, "journal")) &&
            store.Current.Pairs.Single().LastSuccess == confirmed && (await stateStore.LoadAsync(pair.Id))?.ConfirmedAt == confirmed,
            "An unchanged automatic comparison applied a plan or rewrote its baseline");

        var time = File.GetLastWriteTimeUtc(saved);
        await File.WriteAllTextAsync(saved, "edits");
        File.SetLastWriteTimeUtc(saved, time);
        var queued = store.Current.Pairs.Single();
        await store.UpdateAsync(s => s with { Pairs = [queued with { WatchChanges = false }] });
        Require(!await coordinator.RunAutomaticAsync(queued) && await File.ReadAllTextAsync(target) == "saved",
            "The dispatcher started an automatic copy from an outdated configuration");
        await store.UpdateAsync(s => s with { Pairs = [queued] });
        Require(await coordinator.RunAutomaticAsync(store.Current.Pairs.Single()), "Re-enabling automation did not admit the current profile");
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
        internal ManualTimer Timer { get; }
        internal TestClock() => Timer = new(this);
        internal Action? BeforeNextRead { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow()
        {
            var callback = BeforeNextRead;
            BeforeNextRead = null;
            callback?.Invoke();
            return new(GetTimestamp(), TimeSpan.Zero);
        }
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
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
        internal long DueAt { get; private set; } = long.MaxValue;
        internal bool IsArmed => DueAt != long.MaxValue;
        internal Action? Callback { get; set; }
        internal void Fire() { DueAt = long.MaxValue; Callback?.Invoke(); }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Require(period == Timeout.InfiniteTimeSpan, "Background scheduler used a repeating timer");
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + dueTime.Ticks;
            return true;
        }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
