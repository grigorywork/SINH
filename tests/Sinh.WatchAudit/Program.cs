using Sinh.App;
using Sinh.Settings;

var fixture = Directory.CreateTempSubdirectory("sithi-deadline-audit-");
try
{
    var source = fixture.CreateSubdirectory("source").FullName;
    var destination = fixture.CreateSubdirectory("destination").FullName;
    using var store = new SettingsStore(Path.Combine(fixture.FullName, "settings.json"));
    var pair = new FolderPair
    {
        Source = source,
        Destination = destination,
        ApprovedRoots = "approved",
        IntervalMinutes = 15
    };
    await store.UpdateAsync(s => s with { Pairs = [pair] });
    var clock = new SplitClock();
    int calls = 0;
    using var scheduler = new BackgroundScheduler(store, _ =>
    {
        calls++;
        return Task.FromResult(true);
    }, () => false, clock, fixture.FullName);
    clock.Advance(TimeSpan.FromSeconds(1));
    if (calls != 1) throw new InvalidOperationException("The initial scheduled run did not start.");
    clock.Advance(TimeSpan.FromSeconds(30));
    clock.StepUtc(TimeSpan.FromMinutes(20));
    var remaining = clock.Remaining;
    clock.Advance(TimeSpan.FromSeconds(5));
    Console.WriteLine($"UTC step: +20 minutes. Original time until timer callback after the UTC step: {remaining}.");
    Console.WriteLine($"Number of copies five seconds after the UTC step: {calls}.");
    if (calls != 1 || remaining < TimeSpan.FromMinutes(14))
        throw new InvalidOperationException("Audit observation did not reproduce.");
    clock.Advance(remaining);
    if (calls != 2) throw new InvalidOperationException("The timer did not eventually release the overdue scheduled run.");
    Console.WriteLine("Reproduced: without a time-change notification, the pending timer retains the old delay, then runs the overdue copy.");

    await VerifySaveAsync(fixture, "ac", TimeSpan.FromSeconds(3), conserve: false, filter: false);
    await VerifySaveAsync(fixture, "battery", TimeSpan.FromSeconds(8), conserve: true, filter: true);
}
finally
{
    fixture.Delete(recursive: true);
}

static async Task VerifySaveAsync(DirectoryInfo fixture, string label, TimeSpan debounce, bool conserve, bool filter)
{
    var isolated = fixture.CreateSubdirectory(label);
    var source = isolated.CreateSubdirectory("in").FullName;
    var destination = isolated.CreateSubdirectory("out").FullName;
    using var store = new SettingsStore(Path.Combine(isolated.FullName, "settings.json"));
    var pair = new FolderPair
    {
        Source = source,
        Destination = destination,
        ApprovedRoots = "approved",
        WatchChanges = true,
        IncludedExtensions = filter ? [".xlsx"] : []
    };
    await store.UpdateAsync(s => s with { Pairs = [pair], ScanMinutes = 1440 });
    var clock = new SplitClock();
    int calls = 0;
    using var scheduler = new BackgroundScheduler(store, _ =>
    {
        calls++;
        return Task.FromResult(true);
    }, () => false, clock, isolated.FullName, new WindowsPower(conserve));
    clock.Advance(TimeSpan.FromSeconds(35));
    if (calls != 1) throw new InvalidOperationException("Expected one initial run.");

    await File.WriteAllTextAsync(Path.Combine(source, "saved.xlsx"), "saved document fixture");
    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (clock.Remaining > debounce)
        await Task.Delay(TimeSpan.FromMilliseconds(20), wait.Token);
    await Task.Delay(TimeSpan.FromMilliseconds(150));

    clock.Advance(debounce - TimeSpan.FromMilliseconds(1));
    if (calls != 1) throw new InvalidOperationException($"{label}: a file event bypassed the quiet period.");
    clock.Advance(TimeSpan.FromMilliseconds(1));
    if (calls != 2) throw new InvalidOperationException($"{label}: the save did not schedule a copy.");
    Console.WriteLine($"PASS {label}: real local save caused one automatic attempt after {debounce.TotalSeconds} simulated seconds.");

    clock.Advance(TimeSpan.FromSeconds(31));
    var beforeOfficeLock = calls;
    await File.WriteAllTextAsync(Path.Combine(source, "~$saved.xlsx"), "office lock fixture");
    using var waitForLock = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (clock.Remaining > debounce)
        await Task.Delay(TimeSpan.FromMilliseconds(20), waitForLock.Token);
    await Task.Delay(TimeSpan.FromMilliseconds(150));
    clock.Advance(debounce + TimeSpan.FromSeconds(1));
    if (calls != beforeOfficeLock + 1)
        throw new InvalidOperationException($"{label}: could not reproduce a scheduler attempt triggered by an Office lock file.");
    Console.WriteLine($"REPRO {label}: a lock file alone woke the sync scheduler (extension filter: {filter}).");

    var pending = Path.Combine(isolated.FullName, "pending-save.tmp");
    await File.WriteAllTextAsync(pending, "saved document fixture with updated content");
    await ExpectOneAsync("replacing a saved document by rename", () =>
        File.Move(pending, Path.Combine(source, "saved.xlsx"), overwrite: true));

    var ordinaryDirectory = Path.Combine(source, "~$project.xlsx");
    await ExpectOneAsync("creating an ordinary directory with an Office-like prefix", () =>
        Directory.CreateDirectory(ordinaryDirectory));
    await ExpectOneAsync("removing an ordinary directory with an Office-like prefix", () =>
        Directory.Delete(ordinaryDirectory));

    const int fileCount = 600;
    var fileContents = new byte[30 * 1024];
    await ExpectOneAsync($"writing {fileCount} small files in a burst", () =>
        Parallel.For(0, fileCount, new ParallelOptions { MaxDegreeOfParallelism = 4 }, index =>
        {
            var file = Path.Combine(source, $"saved-burst-{index:D4}-документ.xlsx");
            File.WriteAllBytes(file, fileContents);
        }), quietMilliseconds: 500);
    var burstCompleted = calls;
    clock.Advance(TimeSpan.FromMinutes(2));
    if (calls != burstCompleted)
        throw new InvalidOperationException($"{label}: no file changed after the burst, but it scheduled another comparison.");
    Console.WriteLine($"PASS {label}: no additional comparison in two simulated idle minutes after the burst.");

    async Task ExpectOneAsync(string operation, Action change, int quietMilliseconds = 150)
    {
        clock.Advance(TimeSpan.FromSeconds(31));
        var previousCalls = calls;
        change();
        using var waitForChange = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (clock.Remaining > debounce)
            await Task.Delay(TimeSpan.FromMilliseconds(20), waitForChange.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(quietMilliseconds));
        clock.Advance(debounce - TimeSpan.FromMilliseconds(1));
        if (calls != previousCalls)
            throw new InvalidOperationException($"{label}: {operation} bypassed the debounce delay.");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        if (calls != previousCalls + 1)
            throw new InvalidOperationException($"{label}: {operation} did not cause exactly one scheduled attempt.");
        Console.WriteLine($"PASS {label}: {operation} triggered one scheduled comparison (extension filter: {filter}).");
    }
}

internal sealed class SplitClock : TimeProvider
{
    private long elapsed;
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
