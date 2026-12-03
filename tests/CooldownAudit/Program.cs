using Sinh.App;
using Sinh.Settings;

var fixture = Directory.CreateTempSubdirectory("sithi-cooldown-audit-");
try
{
    await CheckAsync(false, [1, 6, 11, 16, 21, 26], 3);
    await CheckAsync(true, [1, 10, 19], 8);
    await CheckClockRollbackAsync();
}
finally
{
    fixture.Delete(recursive: true);
}

async Task CheckAsync(bool conserve, int[] saveTimes, int quietSeconds)
{
    var name = conserve ? "battery" : "ac";
    var directory = fixture.CreateSubdirectory(name);
    var source = directory.CreateSubdirectory("source").FullName;
    var target = directory.CreateSubdirectory("target").FullName;
    using var store = new SettingsStore(Path.Combine(directory.FullName, "settings.json"));
    await store.UpdateAsync(s => s with
    {
        ScanMinutes = 1440,
        Pairs = [new FolderPair { Source = source, Destination = target, ApprovedRoots = "approved", WatchChanges = true }]
    });
    var clock = new SplitClock();
    var attempts = 0;
    using var scheduler = new BackgroundScheduler(store, _ =>
    {
        attempts++;
        return Task.FromResult(true);
    }, () => false, clock, directory.FullName, new WindowsPower(conserve));
    clock.Advance(TimeSpan.FromSeconds(1));
    if (attempts != 1 || clock.Callbacks != 1) throw new InvalidOperationException("Expected one initial scan.");
    var seconds = 1;
    var quiet = TimeSpan.FromSeconds(quietSeconds);
    foreach (var saveAt in saveTimes)
    {
        clock.Advance(TimeSpan.FromSeconds(saveAt - seconds));
        seconds = saveAt;
        await File.WriteAllTextAsync(Path.Combine(source, "saved.txt"), "Saved revision " + saveAt);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (clock.Remaining > quiet)
            await Task.Delay(15, deadline.Token);
        await Task.Delay(120); // Let every notification for this write arrive before advancing synthetic time.
    }
    clock.Advance(TimeSpan.FromSeconds(30 - seconds));
    if (attempts != 1 || clock.Callbacks - 1 != saveTimes.Length)
        throw new InvalidOperationException($"Unexpected pre-cooldown result: {clock.Callbacks} callbacks, {attempts} attempts.");
    Console.WriteLine($"REPRO {name}: {clock.Callbacks - 1} scheduler callbacks while comparison was blocked by cooldown.");
    clock.Advance(TimeSpan.FromMilliseconds(250));
    if (attempts != 2) throw new InvalidOperationException("The queued save did not run once when cooldown ended.");
    Console.WriteLine($"PASS {name}: the queued changes caused one comparison at the end of cooldown.");
}

async Task CheckClockRollbackAsync()
{
    var directory = fixture.CreateSubdirectory("clock-rollback");
    var source = directory.CreateSubdirectory("source").FullName;
    var target = directory.CreateSubdirectory("target").FullName;
    using var store = new SettingsStore(Path.Combine(directory.FullName, "settings.json"));
    await store.UpdateAsync(s => s with
    {
        ScanMinutes = 1440,
        Pairs = [new FolderPair { Source = source, Destination = target, ApprovedRoots = "approved", WatchChanges = true }]
    });
    var clock = new SplitClock();
    var attempts = 0;
    using var scheduler = new BackgroundScheduler(store, _ =>
    {
        attempts++;
        return Task.FromResult(true);
    }, () => false, clock, directory.FullName);

    clock.Advance(TimeSpan.FromSeconds(35));
    if (attempts != 1) throw new InvalidOperationException("Expected one initial comparison.");
    clock.StepUtc(TimeSpan.FromMinutes(-20));
    await File.WriteAllTextAsync(Path.Combine(source, "saved.txt"), "Saved after clock rollback");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (clock.Remaining > TimeSpan.FromSeconds(3))
        await Task.Delay(15, deadline.Token);
    await Task.Delay(120);
    clock.Advance(TimeSpan.FromSeconds(35));
    if (attempts != 1) throw new InvalidOperationException("The rollback observation did not reproduce.");
    Console.WriteLine("REPRO: moving UTC back by 20 minutes blocked a real watcher save beyond both elapsed debounce and cooldown.");
    clock.Advance(TimeSpan.FromMinutes(20));
    if (attempts != 2) throw new InvalidOperationException("The queued save was lost after the clock caught up.");
    Console.WriteLine("PASS: the queued save was eventually processed once after the UTC clock caught up.");
}

internal sealed class SplitClock : TimeProvider
{
    private long elapsed;
    internal int Callbacks { get; private set; }
    private DateTimeOffset utc = new(2026, 12, 3, 17, 0, 0, TimeSpan.Zero);
    private readonly ManualTimer timer;
    internal SplitClock() => timer = new(this);
    internal TimeSpan Remaining => TimeSpan.FromTicks(timer.DueAt - elapsed);
    public override DateTimeOffset GetUtcNow() => utc;
    public override long GetTimestamp() => elapsed;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    internal void StepUtc(TimeSpan duration) => utc += duration;
    internal void Advance(TimeSpan duration)
    {
        var end = elapsed + duration.Ticks;
        while (timer.DueAt <= end)
        {
            utc += TimeSpan.FromTicks(timer.DueAt - elapsed);
            elapsed = timer.DueAt;
            Callbacks++;
            timer.Fire();
        }
        utc += TimeSpan.FromTicks(end - elapsed);
        elapsed = end;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        timer.Invoke = () => callback(state);
        timer.Change(dueTime, period);
        return timer;
    }

    private sealed class ManualTimer(SplitClock clock) : ITimer
    {
        internal long DueAt { get; private set; }
        internal Action? Invoke { get; set; }
        internal void Fire()
        {
            DueAt = long.MaxValue;
            Invoke?.Invoke();
        }
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Expected a single deadline.");
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.elapsed + dueTime.Ticks;
            return true;
        }
        public void Dispose() => DueAt = long.MaxValue;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
