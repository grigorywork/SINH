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
        Require(clock.Timer.Period == Timeout.InfiniteTimeSpan, "Manual-only profile kept the background timer running");
        await scheduler.PollAsync();
        Require(calls == 0, "Manual-only profile triggered a scan");

        pair = pair with { AutoOnConnect = true };
        await store.UpdateAsync(s => s with { Pairs = [pair] });
        Require(clock.Timer.Period == TimeSpan.FromSeconds(2), "Enabling automation did not arm the timer");
        clock.BeforeNextRead = () => store.UpdateAsync(s => s with { Pairs = [pair with { AutoOnConnect = false }] }).GetAwaiter().GetResult();
        await scheduler.PollAsync();
        Require(calls == 0, "Automation disabled during a probe still triggered a scan");
        await scheduler.PollAsync();
        Require(clock.Timer.Period == Timeout.InfiniteTimeSpan, "Disabling automation left the timer armed");
        await store.UpdateAsync(s => s with { Pairs = [pair] });
        await scheduler.PollAsync();
        Require(calls == 1, "Connect-only profile did not synchronize on connection");
        clock.Advance(TimeSpan.FromDays(2));
        await scheduler.PollAsync();
        Require(calls == 1, "Connect-only profile did an unscheduled scan while still connected");

        Directory.Delete(destination);
        clock.Advance(TimeSpan.FromSeconds(2));
        await scheduler.PollAsync();
        Directory.CreateDirectory(destination);
        clock.Advance(TimeSpan.FromSeconds(2));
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
        Require(clock.Timer.Period == Timeout.InfiniteTimeSpan, "Pausing all pairs left the timer armed");
        await VerifyUnchangedRunAsync(root, source, destination, saved);
        Console.WriteLine("PASS idle scheduler, USB reconnect, watcher debounce, exclusions, file types and control scan; unchanged run leaves state and journal alone");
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
        internal ManualTimer Timer { get; } = new();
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
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timer.Change(dueTime, period);
            return Timer;
        }
    }

    private sealed class ManualTimer : ITimer
    {
        internal TimeSpan Period { get; private set; }
        public bool Change(TimeSpan dueTime, TimeSpan period) { Period = period; return true; }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
