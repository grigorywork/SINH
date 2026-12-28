using System.IO;
using Microsoft.Win32;
using Sinh.Settings;

namespace Sinh.App;

internal enum SyncRunResult { Completed, Deferred, Skipped, Failed }

internal sealed class BackgroundScheduler : IDisposable
{
    private static readonly TimeSpan FolderProbeInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BatteryProbeInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan EventDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan BatteryEventDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan SignalDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DeviceReadyRetry = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DeviceReadyWindow = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan BusyDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromDays(30);

    private sealed class Schedule : IDisposable
    {
        internal FolderPair? Resolved;
        internal (ulong, ulong) MountNumbers;
        private long lastAttemptTicks = long.MinValue;
        internal TimeSpan NextProbe;
        internal TimeSpan NextWatchAttempt;
        private TimeSpan retryDelay;
        internal TimeSpan RetryAt { get; private set; }
        internal bool ConnectionPending;
        internal CalendarSyncSchedule? Calendar;
        internal DateOnly? CalendarDay;
        internal long DirtyAt;
        internal int WatchFailed;
        internal FolderWatchers Watchers { get; }
        internal TimeSpan? LastAttempt
        {
            get
            {
                var ticks = Volatile.Read(ref lastAttemptTicks);
                return ticks == long.MinValue ? null : TimeSpan.FromTicks(ticks);
            }
            set => Volatile.Write(ref lastAttemptTicks, value?.Ticks ?? long.MinValue);
        }
        internal TimeSpan ReadyAt => LastAttempt is { } last ? last + FolderProbeInterval : TimeSpan.Zero;

        internal void ClearRetry()
        {
            RetryAt = retryDelay = TimeSpan.Zero;
        }

        internal void DelayRetry(TimeSpan now, bool busy = false)
        {
            if (busy)
            {
                RetryAt = now + BusyDelay;
                return;
            }
            retryDelay = retryDelay == TimeSpan.Zero ? InitialRetryDelay :
                TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaximumRetryDelay.Ticks));
            RetryAt = now + retryDelay;
        }

        internal Schedule(BackgroundScheduler owner)
        {
            Watchers = new(() =>
            {
                var timestamp = owner.clock.GetTimestamp();
                Interlocked.Exchange(ref DirtyAt, timestamp);
                var cooldown = ReadyAt - owner.clock.GetElapsedTime(owner.origin, timestamp);
                var quiet = owner.ChangeDelay;
                owner.WakeIn(cooldown > quiet ? cooldown : quiet);
            }, () =>
            {
                Interlocked.Exchange(ref WatchFailed, 1);
                owner.WakeIn(SignalDelay);
            });
        }

        public void Dispose() => Watchers.Dispose();
    }

    private readonly SettingsStore store;
    private readonly Func<FolderPair, Task<SyncRunResult>> run;
    private readonly Func<bool> isBusy;
    private readonly WindowsPower? power;
    private readonly TimeProvider clock;
    private readonly string dataDirectory;
    private readonly DateTimeOffset started;
    private readonly long origin;
    private readonly Dictionary<Guid, Schedule> schedules = [];
    private readonly object timerGate = new();
    private readonly ITimer timer;
    private AppSettings observedSettings;
    private long armedAt;
    private TimeSpan armedFor = Timeout.InfiniteTimeSpan;
    private int probeRequested;
    private long deviceReadyUntil;
    private int polling;
    private volatile bool disposed;

    internal BackgroundScheduler(SettingsStore store, Func<FolderPair, Task<SyncRunResult>> run, Func<bool> isBusy,
        TimeProvider? clock = null, string? dataDirectory = null, WindowsPower? power = null)
    {
        this.store = store;
        this.run = run;
        this.isBusy = isBusy;
        this.clock = clock ?? TimeProvider.System;
        this.dataDirectory = dataDirectory ?? App.DataDirectory;
        this.power = power;
        observedSettings = store.Current;
        started = this.clock.GetUtcNow();
        origin = this.clock.GetTimestamp();
        timer = this.clock.CreateTimer(async _ => await OnTimerAsync().ConfigureAwait(false), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        store.Changed += SettingsChanged;
        if (ReferenceEquals(this.clock, TimeProvider.System)) SystemEvents.TimeChanged += TimeChanged;
        if (power != null)
        {
            power.Changed += RequestProbe;
            power.Resumed += RequestResume;
        }
        if (observedSettings.Pairs.Any(IsEnabled)) WakeIn(SignalDelay);
    }

    internal static bool IsEnabled(FolderPair pair) =>
        !pair.Paused && pair.ApprovedRoots != null && (pair.AutoOnConnect || pair.WatchChanges || pair.IntervalMinutes > 0 || pair.Calendar != null);

    private TimeSpan ChangeDelay => power?.Conserve == true ? BatteryEventDelay : EventDelay;
    private TimeSpan Elapsed => clock.GetElapsedTime(origin);

    private void SettingsChanged(object? sender, AppSettings settings)
    {
        var previous = Interlocked.Exchange(ref observedSettings, settings);
        if (ReferenceEquals(previous.Pairs, settings.Pairs) && previous.ScanMinutes == settings.ScanMinutes) return;
        if (previous.Pairs.Any(IsEnabled) || settings.Pairs.Any(IsEnabled))
        {
            Interlocked.Exchange(ref probeRequested, 1);
            WakeIn(SignalDelay);
        }
    }

    internal void RequestProbe()
    {
        if (!store.Current.Pairs.Any(pair => IsEnabled(pair) && (pair.AutoOnConnect || pair.WatchChanges))) return;
        Interlocked.Exchange(ref probeRequested, 1);
        WakeIn(SignalDelay);
    }

    internal void RequestDeviceProbe(bool arrived)
    {
        if (arrived && store.Current.Pairs.Any(pair => pair.AutoOnConnect && IsEnabled(pair)))
            Interlocked.Exchange(ref deviceReadyUntil, (Elapsed + DeviceReadyWindow).Ticks);
        RequestProbe();
    }

    private void RequestResume()
    {
        if (!store.Current.Pairs.Any(IsEnabled)) return;
        Interlocked.Exchange(ref probeRequested, 1);
        WakeIn(SignalDelay, replace: true);
    }

    private void TimeChanged(object? sender, EventArgs e)
    {
        if (store.Current.Pairs.Any(pair => pair.Calendar != null && IsEnabled(pair))) RequestResume();
    }

    private (DateOnly Day, DateTimeOffset At)? CalendarSlot(FolderPair pair, Schedule schedule, DateTimeOffset now)
    {
        if (pair.Calendar == null) return null;
        var last = pair.LastCalendarDay;
        if (schedule.CalendarDay is { } handled && (last == null || handled > last)) last = handled;
        return pair.Calendar.NextSlot(now, clock.LocalTimeZone, last);
    }

    private void WakeIn(TimeSpan due, bool replace = false)
    {
        lock (timerGate)
        {
            if (disposed) return;
            var now = clock.GetTimestamp();
            if (due < SignalDelay) due = SignalDelay;
            // A wall-clock correction can leave a calendar deadline outside the native timer range.
            if (due > MaximumTimerDelay) due = MaximumTimerDelay;
            if (!replace && armedFor != Timeout.InfiniteTimeSpan && armedFor - clock.GetElapsedTime(armedAt, now) <= due) return;
            timer.Change(due, Timeout.InfiniteTimeSpan);
            armedAt = now;
            armedFor = due;
        }
    }

    private async Task OnTimerAsync()
    {
        lock (timerGate)
        {
            if (disposed || armedFor == Timeout.InfiniteTimeSpan) return;
            armedFor = Timeout.InfiniteTimeSpan;
        }
        await PollAsync().ConfigureAwait(false);
    }

    internal async Task PollAsync()
    {
        if (disposed) return;
        if (Interlocked.CompareExchange(ref polling, 1, 0) != 0)
        {
            WakeIn(BusyDelay);
            return;
        }
        var next = Timeout.InfiniteTimeSpan;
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
                        armedFor = Timeout.InfiniteTimeSpan;
                    }
                }
                return;
            }
            next = BusyDelay;
            if (isBusy()) return;
            var forceProbe = Interlocked.Exchange(ref probeRequested, 0) != 0;
            IReadOnlyDictionary<Guid, string>? mounts = null;
            foreach (var pair in pairs)
            {
                if (disposed || isBusy()) break;
                if (!schedules.TryGetValue(pair.Id, out var schedule))
                {
                    schedules[pair.Id] = schedule = new(this);
                    if (pair.LastSuccess is { } success && success >= started)
                    {
                        var age = clock.GetUtcNow() - success;
                        if (age >= TimeSpan.Zero) schedule.LastAttempt = Elapsed - age;
                    }
                }
                var dirtyAt = Volatile.Read(ref schedule.DirtyAt);
                try
                {
                    if (schedule.Calendar != pair.Calendar)
                    {
                        schedule.Calendar = pair.Calendar;
                        schedule.CalendarDay = null;
                    }
                    var now = Elapsed;
                    var utc = clock.GetUtcNow();
                    var slot = CalendarSlot(pair, schedule, utc);
                    var calendarDue = slot is { } deadline && deadline.At <= utc;
                    var interval = pair.Calendar == null && pair.IntervalMinutes > 0 ? pair.IntervalMinutes : settings.ScanMinutes;
                    var cooledDown = now >= schedule.ReadyAt;
                    var intervalDue = cooledDown && ((pair.Calendar == null && pair.IntervalMinutes > 0) || pair.WatchChanges) &&
                        (schedule.LastAttempt is not { } last || now - last >= TimeSpan.FromMinutes(interval));
                    var eventDue = cooledDown && pair.WatchChanges && dirtyAt != 0 && clock.GetElapsedTime(dirtyAt) >= ChangeDelay;
                    var watcherFailed = Interlocked.Exchange(ref schedule.WatchFailed, 0) != 0;
                    if (watcherFailed) schedule.Dispose();
                    if (!calendarDue && !intervalDue && !eventDue && !pair.AutoOnConnect && !pair.WatchChanges)
                    {
                        schedule.Dispose();
                        continue;
                    }
                    if (schedule.Resolved == null && !forceProbe && !watcherFailed && now < schedule.NextProbe) continue;
                    if ((now >= schedule.RetryAt && (calendarDue || intervalDue || eventDue)) ||
                        forceProbe || watcherFailed || now >= schedule.NextProbe)
                        ProbeFolders(pair, schedule, now, ref mounts);

                    var connected = pair.AutoOnConnect && schedule.ConnectionPending;
                    if (schedule.Resolved == null || now < schedule.RetryAt || (!connected && !calendarDue && !intervalDue && !eventDue)) continue;
                    if (disposed || !ReferenceEquals(pair, store.Current.Pairs.FirstOrDefault(p => p.Id == pair.Id))) continue;
                    // Keep a newer notification if one arrived while the folders were being probed.
                    Interlocked.CompareExchange(ref schedule.DirtyAt, 0, dirtyAt);
                    var result = await run(pair).ConfigureAwait(false);
                    if (result is SyncRunResult.Completed or SyncRunResult.Skipped)
                    {
                        schedule.LastAttempt = Elapsed;
                        schedule.ConnectionPending = false;
                        schedule.ClearRetry();
                    }
                    else
                    {
                        Interlocked.CompareExchange(ref schedule.DirtyAt, dirtyAt, 0);
                        var finished = Elapsed;
                        // Scheduled-only executions still follow their configured interval after a real error.
                        if (result == SyncRunResult.Failed && !connected && !pair.WatchChanges)
                            schedule.LastAttempt = finished;
                        schedule.DelayRetry(finished, result == SyncRunResult.Deferred && isBusy());
                    }
                    if (calendarDue && slot is { } handled && result != SyncRunResult.Deferred)
                    {
                        schedule.CalendarDay = handled.Day;
                        await store.UpdateAsync(current =>
                        {
                            var currentPair = current.Pairs.FirstOrDefault(p => p.Id == pair.Id);
                            if (currentPair == null || currentPair.Calendar != pair.Calendar || currentPair.ApprovedRoots != pair.ApprovedRoots ||
                                currentPair.Source != pair.Source || currentPair.Destination != pair.Destination ||
                                currentPair.LastCalendarDay is { } previous && previous >= handled.Day) return current;
                            return current with
                            {
                                Pairs = current.Pairs.Select(p => p.Id == pair.Id ? p with { LastCalendarDay = handled.Day } : p).ToArray()
                            };
                        }).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Interlocked.CompareExchange(ref schedule.DirtyAt, dirtyAt, 0);
                    schedule.DelayRetry(Elapsed);
                    System.Diagnostics.Debug.WriteLine("SITHI scheduler: " + ex.Message);
                }
            }
            if (!disposed) next = NextWake(pairs, settings.ScanMinutes);
        }
        catch (OperationCanceledException) when (disposed) { }
        finally
        {
            Volatile.Write(ref polling, 0);
            if (disposed) ReleaseWatchers();
            else if (next != Timeout.InfiniteTimeSpan) WakeIn(next);
        }
    }

    private TimeSpan NextWake(FolderPair[] pairs, int scanMinutes)
    {
        var now = Elapsed;
        var utc = clock.GetUtcNow();
        var delay = TimeSpan.MaxValue;
        foreach (var pair in pairs)
        {
            if (!schedules.TryGetValue(pair.Id, out var schedule)) return BusyDelay;
            var due = TimeSpan.MaxValue;
            if (pair.WatchChanges || pair.AutoOnConnect || (schedule.Resolved == null && pair.Calendar == null))
                due = schedule.NextProbe - now;
            if (CalendarSlot(pair, schedule, utc) is { } slot)
            {
                var calendarDue = slot.At - utc;
                if (calendarDue <= TimeSpan.Zero && schedule.Resolved == null)
                    calendarDue = schedule.NextProbe - now;
                var earliestRetry = schedule.RetryAt - now;
                if (earliestRetry > calendarDue) calendarDue = earliestRetry;
                if (calendarDue <= TimeSpan.Zero) calendarDue = BusyDelay;
                if (calendarDue < due) due = calendarDue;
            }
            if (schedule.Resolved != null)
            {
                var runDue = TimeSpan.MaxValue;
                if (pair.WatchChanges || (pair.Calendar == null && pair.IntervalMinutes > 0))
                {
                    var interval = TimeSpan.FromMinutes(pair.Calendar == null && pair.IntervalMinutes > 0 ? pair.IntervalMinutes : scanMinutes);
                    runDue = schedule.LastAttempt is { } last ? last + interval - now : TimeSpan.Zero;
                }
                var dirtyAt = Volatile.Read(ref schedule.DirtyAt);
                if (pair.WatchChanges && dirtyAt != 0)
                {
                    var debounce = ChangeDelay - clock.GetElapsedTime(dirtyAt);
                    var cooldown = schedule.ReadyAt - now;
                    var eventDue = debounce > cooldown ? debounce : cooldown;
                    if (eventDue < runDue) runDue = eventDue;
                }
                if (pair.AutoOnConnect && schedule.ConnectionPending) runDue = TimeSpan.Zero;
                var retryDue = schedule.RetryAt - now;
                if (retryDue > runDue) runDue = retryDue;
                if (runDue <= TimeSpan.Zero) runDue = BusyDelay;
                if (runDue < due) due = runDue;
            }
            // After a failed attempt, retry with a delay instead of spinning on an overdue deadline.
            if (due <= TimeSpan.Zero) due = BusyDelay;
            if (due < delay) delay = due;
        }
        return delay;
    }

    private void ProbeFolders(FolderPair pair, Schedule schedule, TimeSpan now, ref IReadOnlyDictionary<Guid, string>? mounts)
    {
        var previous = schedule.Resolved;
        if (pair.SourceVolumeId != null || pair.UsbId != null) mounts ??= WindowsVolumes.Mounts();
        var resolved = WindowsVolumes.Resolve(pair, mounts);
        schedule.Resolved = resolved != null && Directory.Exists(resolved.Source) && Directory.Exists(resolved.Destination) ? resolved : null;
        schedule.NextProbe = now + (power?.Conserve == true ? BatteryProbeInterval : FolderProbeInterval);
        if (schedule.Resolved is not { } available)
        {
            // Windows can broadcast arrival before the volume mount and its folders are usable.
            if (pair.AutoOnConnect && now.Ticks < Volatile.Read(ref deviceReadyUntil))
                schedule.NextProbe = now + DeviceReadyRetry;
            schedule.ConnectionPending = false;
            schedule.Dispose();
            return;
        }

        var currentMounts = WindowsVolumes.MountNumbers(available);
        if (previous != null && currentMounts != schedule.MountNumbers)
        {
            // A Linux unmount/remount can arrive as one event, with both paths unchanged.
            previous = null;
            schedule.Dispose();
        }
        schedule.MountNumbers = currentMounts;
        if (pair.AutoOnConnect && (previous?.Source != available.Source || previous.Destination != available.Destination))
        {
            schedule.ConnectionPending = true;
            schedule.ClearRetry();
        }
        if (pair.WatchChanges && now < schedule.NextWatchAttempt) return;

        try { schedule.Watchers.Update(available, pair.WatchChanges, dataDirectory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            schedule.NextWatchAttempt = now + FolderProbeInterval;
            System.Diagnostics.Debug.WriteLine("SITHI watcher: " + ex.Message);
        }
    }

    internal async Task<bool> EjectWithWatchersReleasedAsync(IReadOnlyList<string> drives, Func<Task<bool>> eject)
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
            if (disposed) throw new IOException("Дождитесь завершения проверки носителей и повторите извлечение.");
            var affected = schedules.Values.Where(schedule => schedule.Resolved is { } pair &&
                WindowsVolumes.AffectedByEject(pair, drives)).ToArray();
            foreach (var schedule in affected)
            {
                schedule.Dispose();
                schedule.NextProbe = TimeSpan.Zero;
            }
            var confirmed = await eject().ConfigureAwait(false);
            if (confirmed)
                foreach (var schedule in affected)
                {
                    schedule.Resolved = null;
                    schedule.ConnectionPending = false;
                }
            return confirmed;
        }
        finally
        {
            Volatile.Write(ref polling, 0);
            if (disposed) ReleaseWatchers();
            else RequestProbe();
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
            if (ReferenceEquals(clock, TimeProvider.System)) SystemEvents.TimeChanged -= TimeChanged;
            if (power != null)
            {
                power.Changed -= RequestProbe;
                power.Resumed -= RequestResume;
            }
            timer.Dispose();
        }
        ReleaseWatchers();
    }
}
