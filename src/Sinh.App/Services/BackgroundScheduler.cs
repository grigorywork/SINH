using System.IO;
using Sinh.Settings;
using Sinh.Core;

namespace Sinh.App;

internal sealed class BackgroundScheduler : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FolderProbeInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EventDelay = TimeSpan.FromSeconds(3);

    private sealed class Schedule : IDisposable
    {
        internal FolderPair? Resolved;
        internal DateTimeOffset LastAttempt;
        internal DateTimeOffset NextProbe;
        internal DateTimeOffset NextWatchAttempt;
        internal bool ConnectionPending;
        internal long DirtyAt;
        internal int WatchFailed;
        internal string? WatchKey;
        internal readonly List<FileSystemWatcher> Watchers = [];
        public void Dispose()
        {
            foreach (var watcher in Watchers) watcher.Dispose();
            Watchers.Clear();
            WatchKey = null;
        }
    }

    private readonly SettingsStore store;
    private readonly Func<FolderPair, Task<bool>> run;
    private readonly Func<bool> isBusy;
    private readonly TimeProvider clock;
    private readonly string dataDirectory;
    private readonly DateTimeOffset started;
    private readonly Dictionary<Guid, Schedule> schedules = [];
    private readonly object timerGate = new();
    private readonly ITimer timer;
    private bool timerRunning;
    private int polling;
    private volatile bool disposed;

    internal BackgroundScheduler(SettingsStore store, Func<FolderPair, Task<bool>> run, Func<bool> isBusy,
        TimeProvider? clock = null, string? dataDirectory = null)
    {
        this.store = store;
        this.run = run;
        this.isBusy = isBusy;
        this.clock = clock ?? TimeProvider.System;
        this.dataDirectory = dataDirectory ?? App.DataDirectory;
        started = this.clock.GetUtcNow();
        timer = this.clock.CreateTimer(async _ => await PollAsync().ConfigureAwait(false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        store.Changed += SettingsChanged;
        StartTimer();
    }

    private static bool IsEnabled(FolderPair pair) =>
        !pair.Paused && pair.ApprovedRoots != null && (pair.AutoOnConnect || pair.WatchChanges || pair.IntervalMinutes > 0);

    private void SettingsChanged(object? sender, AppSettings settings) => StartTimer();

    private void StartTimer()
    {
        lock (timerGate)
        {
            if (disposed || timerRunning || !store.Current.Pairs.Any(IsEnabled)) return;
            timer.Change(PollInterval, PollInterval);
            timerRunning = true;
        }
    }

    internal async Task PollAsync()
    {
        if (disposed || Interlocked.CompareExchange(ref polling, 1, 0) != 0) return;
        try
        {
            var settings = store.Current;
            var pairs = settings.Pairs.Where(IsEnabled).ToArray();
            foreach (var removed in schedules.Keys.Except(pairs.Select(p => p.Id)).ToArray())
            {
                schedules[removed].Dispose();
                schedules.Remove(removed);
            }
            if (pairs.Length == 0)
            {
                lock (timerGate)
                {
                    if (!disposed && !store.Current.Pairs.Any(IsEnabled))
                    {
                        timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                        timerRunning = false;
                    }
                }
                return;
            }
            if (isBusy()) return;

            IReadOnlyDictionary<Guid, string>? mounts = null;
            foreach (var pair in pairs)
            {
                if (disposed || isBusy()) break;
                if (!schedules.TryGetValue(pair.Id, out var schedule))
                {
                    schedules[pair.Id] = schedule = new();
                    if (pair.LastSuccess is { } success && success >= started) schedule.LastAttempt = success;
                }
                try
                {
                    var now = clock.GetUtcNow();
                    var dirtyAt = Volatile.Read(ref schedule.DirtyAt);
                    var interval = pair.IntervalMinutes > 0 ? pair.IntervalMinutes : settings.ScanMinutes;
                    var cooledDown = now - schedule.LastAttempt >= FolderProbeInterval;
                    var intervalDue = cooledDown && (pair.IntervalMinutes > 0 || pair.WatchChanges) &&
                        now - schedule.LastAttempt >= TimeSpan.FromMinutes(interval);
                    var eventDue = cooledDown && pair.WatchChanges && dirtyAt != 0 && clock.GetElapsedTime(dirtyAt) >= EventDelay;
                    var watcherFailed = Interlocked.Exchange(ref schedule.WatchFailed, 0) != 0;
                    if (watcherFailed) schedule.Dispose();
                    if (!intervalDue && !eventDue && !pair.AutoOnConnect && !pair.WatchChanges)
                    {
                        schedule.Dispose();
                        continue;
                    }
                    if (schedule.Resolved == null && !watcherFailed && now < schedule.NextProbe) continue;
                    if (intervalDue || eventDue || watcherFailed || now >= schedule.NextProbe)
                    {
                        var previous = schedule.Resolved;
                        if (pair.SourceVolumeId != null || pair.UsbId != null) mounts ??= WindowsVolumes.Mounts();
                        var resolved = WindowsVolumes.Resolve(pair, mounts);
                        schedule.Resolved = resolved != null && Directory.Exists(resolved.Source) && Directory.Exists(resolved.Destination) ? resolved : null;
                        schedule.NextProbe = now + (pair.AutoOnConnect ? PollInterval : FolderProbeInterval);
                        if (schedule.Resolved == null)
                        {
                            schedule.ConnectionPending = false;
                            schedule.Dispose();
                            continue;
                        }
                        if (pair.AutoOnConnect && (previous?.Source != schedule.Resolved.Source || previous.Destination != schedule.Resolved.Destination))
                            schedule.ConnectionPending = true;
                        if (!pair.WatchChanges || now >= schedule.NextWatchAttempt)
                        {
                            try { SetWatchers(schedule, schedule.Resolved, pair.WatchChanges); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
                            {
                                schedule.NextWatchAttempt = now + FolderProbeInterval;
                                System.Diagnostics.Debug.WriteLine("SITHI watcher: " + ex.Message);
                            }
                        }
                    }

                    var connected = pair.AutoOnConnect && schedule.ConnectionPending;
                    if (schedule.Resolved == null || (!connected && !intervalDue && !eventDue)) continue;
                    // Keep a newer notification if one arrived while the folders were being probed.
                    Interlocked.CompareExchange(ref schedule.DirtyAt, 0, dirtyAt);
                    if (await run(schedule.Resolved).ConfigureAwait(false))
                    {
                        schedule.LastAttempt = clock.GetUtcNow();
                        schedule.ConnectionPending = false;
                    }
                    else
                    {
                        Interlocked.CompareExchange(ref schedule.DirtyAt, dirtyAt, 0);
                        break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    System.Diagnostics.Debug.WriteLine("SITHI scheduler: " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (disposed) { }
        finally
        {
            Volatile.Write(ref polling, 0);
            if (disposed) ReleaseWatchers();
        }
    }

    private void SetWatchers(Schedule schedule, FolderPair pair, bool enabled)
    {
        var key = enabled ? pair.Source + "\n" + pair.Destination + "\n" + string.Join('\n', pair.Exclusions) + "\n|\n" + string.Join('\n', pair.IncludedExtensions) : null;
        if (schedule.WatchKey == key) return;
        schedule.Dispose();
        if (!enabled) return;
        var request = SyncScope.ExcludeInternalDirectory(new(pair.Id, pair.Source, pair.Destination, Exclusions: pair.Exclusions.ToArray()), dataDirectory);
        var exclusions = new ExclusionRules(request.Exclusions);
        var types = FileTypeFilter.Normalize(pair.IncludedExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Watch(string path, NotifyFilters notify, bool filterFiles)
        {
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = notify,
                InternalBufferSize = 16384
            };
            schedule.Watchers.Add(watcher);
            void MarkDirty()
            {
                if (!disposed) Interlocked.Exchange(ref schedule.DirtyAt, clock.GetTimestamp());
            }
            void Signal(string fullPath)
            {
                if (filterFiles && !types.Contains(Path.GetExtension(fullPath))) return;
                // The watcher already reports paths under its root.
                if (!exclusions.MatchesPathOrParent(Path.GetRelativePath(path, fullPath))) MarkDirty();
            }
            watcher.Changed += (_, e) => Signal(e.FullPath);
            watcher.Created += (_, e) => Signal(e.FullPath);
            watcher.Deleted += (_, e) => Signal(e.FullPath);
            watcher.Renamed += (_, e) => { Signal(e.OldFullPath); Signal(e.FullPath); };
            watcher.Error += (_, e) =>
            {
                if (e.GetException() is not InternalBufferOverflowException) Interlocked.Exchange(ref schedule.WatchFailed, 1);
                MarkDirty();
            };
            watcher.EnableRaisingEvents = true;
        }

        try
        {
            const NotifyFilters fileEvents = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            foreach (var path in new[] { pair.Source, pair.Destination })
            {
                if (types.Count == 0) Watch(path, fileEvents | NotifyFilters.DirectoryName, false);
                else
                {
                    Watch(path, fileEvents, true);
                    Watch(path, NotifyFilters.DirectoryName, false);
                }
            }
            schedule.WatchKey = key;
        }
        catch
        {
            schedule.Dispose();
            throw;
        }
    }

    internal async Task ReleaseDriveWatchersAsync(string drive)
    {
        var deadline = Environment.TickCount64 + 3000;
        while (Interlocked.CompareExchange(ref polling, 1, 0) != 0)
        {
            if (disposed || Environment.TickCount64 >= deadline)
                throw new IOException("Дождитесь завершения проверки носителей и повторите извлечение.");
            await Task.Delay(30).ConfigureAwait(false);
        }
        try
        {
            foreach (var schedule in schedules.Values)
            {
                if (!schedule.Watchers.Any(w => string.Equals(Path.GetPathRoot(w.Path), drive, StringComparison.OrdinalIgnoreCase))) continue;
                schedule.Dispose();
                schedule.NextProbe = DateTimeOffset.MinValue;
            }
        }
        finally
        {
            Volatile.Write(ref polling, 0);
            if (disposed) ReleaseWatchers();
        }
    }

    private void ReleaseWatchers()
    {
        if (Interlocked.CompareExchange(ref polling, 1, 0) != 0) return;
        foreach (var schedule in schedules.Values) schedule.Dispose();
        schedules.Clear();
        Volatile.Write(ref polling, 0);
    }

    public void Dispose()
    {
        lock (timerGate)
        {
            disposed = true;
            store.Changed -= SettingsChanged;
            timer.Dispose();
        }
        ReleaseWatchers();
    }
}
