using Sinh.Settings;

if (args.Length > 0 && args[0] == "--benchmark") return await BenchmarkChecks.RunAsync(args.Length > 1 ? args[1] : "artifacts/benchmark.json", args.Contains("--planner-only"));
if (args is ["--smb-interruption", var smbFixture, var smbDestination])
    return await SmbInterruptionChecks.RunAsync(smbFixture, smbDestination);

if (args.Length > 0 && args[0] == "--soak")
{
    var seconds = args.Length > 1 ? int.Parse(args[1]) : 3600;
    var seed = args.Length > 2 ? int.Parse(args[2]) : 900000;
    var report = args.Length > 3 ? args[3] : "artifacts/soak-report.json";
    var minimumCases = args.Length > 4 ? int.Parse(args[4]) : 0;
    return await SoakChecks.RunAsync(seconds, seed, report, minimumCases, args.Contains("--no-history"));
}

var failures = 0;
var count = 0;
async Task Check(string name, Func<Task> run)
{
    count++;
    try { await run(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex); }
}
void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
var temp = Path.Combine(Path.GetTempPath(), "sinh-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    await Check("safe defaults", async () =>
    {
        using var store = new SettingsStore(Path.Combine(temp, "defaults.json")); await store.LoadAsync();
        Require(!store.Current.AutoStart && store.Current.Pairs.Count == 0 && !store.Current.ShowPlanBeforeSync, "Unexpected startup or review defaults");
        Require(store.Current.NotifySuccess && !store.Current.ShowSyncSummary, "Expected tray success only by default");
        Require(store.Current.ArchiveSmallFiles && store.Current.ArchiveMinimumFiles == 300 &&
            store.Current.ArchiveMinimumMiB == 8 && !store.Current.MiniPairs, "Unexpected transfer or view defaults");
        Require(store.Current.HistoryRetentionDays == 0 && store.Current.HistoryLimitMiB == 4096, "Unexpected history defaults");
        var p = new FolderPair(); Require(p.Mode == SyncMode.Updates && !p.AllowDeletes && !p.AutoOnConnect && p.IntervalMinutes == 0, "Unsafe pair defaults");
    });
    await Check("calendar schedules skip duplicate days, catch up once and survive reload", async () =>
    {
        var utc = TimeZoneInfo.Utc;
        var now = new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
        var everyOther = CalendarSyncSchedule.Create(CalendarFrequency.EveryOtherDay, new TimeOnly(9, 0), DayOfWeek.Monday, now, utc);
        Require(everyOther.NextSlot(now, utc, null).At == now.AddHours(1), "First alternate-day slot was not anchored");
        var later = now.AddDays(5).AddHours(2);
        var missed = everyOther.NextSlot(later, utc, null);
        Require(missed.At == now.AddDays(4).AddHours(1) &&
            everyOther.NextSlot(later, utc, missed.Day).At == now.AddDays(6).AddHours(1), "Missed alternate-day slots were replayed or skipped incorrectly");
        var weekly = CalendarSyncSchedule.Create(CalendarFrequency.Weekly, new TimeOnly(7, 0), DayOfWeek.Monday, now, utc);
        Require(weekly.NextSlot(now, utc, null).At == now.AddDays(7).AddHours(-1), "Weekly slot repeated on the day it was configured after its time");
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
        var year = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1), start, end);
        var eastern = TimeZoneInfo.CreateCustomTimeZone("Calendar test", TimeSpan.FromHours(-5), "Calendar test", "Standard time", "Summer time", [year]);
        var springDay = new DateOnly(2026, 3, 8);
        var spring = new CalendarSyncSchedule(CalendarFrequency.Daily, new TimeOnly(2, 30), springDay);
        Require(spring.NextSlot(new DateTimeOffset(2026, 3, 8, 6, 0, 0, TimeSpan.Zero), eastern, null).At ==
            new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), "A missing spring-forward time did not move to the first valid minute");
        var path = Path.Combine(temp, "calendar-settings.json");
        using (var store = new SettingsStore(path))
            await store.UpdateAsync(s => s with { Pairs = [new FolderPair { Source = "A", Destination = "B", Calendar = everyOther, LastCalendarDay = missed.Day }] });
        using var reloaded = new SettingsStore(path);
        await reloaded.LoadAsync();
        Require(reloaded.Current.Pairs.Single() is { } pair && pair.Calendar == everyOther && pair.LastCalendarDay == missed.Day,
            "Calendar and handled slot did not survive reload");
    });
    await Check("atomic settings roundtrip, Unicode, schema migration", async () =>
    {
        var path = Path.Combine(temp, "roundtrip.json");
        using (var store = new SettingsStore(path)) await store.UpdateAsync(s => s with { Pairs = [new() { Name = "Капля 🌊", Source = "/α", Destination = "/б" }], Appearance = s.Appearance with { Scale = 1.15, Theme = Theme.Dark }, ShowPlanBeforeSync = true, ShowSyncSummary = true, NotifySuccess = false, HistoryRetentionDays = 60 });
        using var loaded = new SettingsStore(path); await loaded.LoadAsync();
        Require(loaded.Current.Pairs[0].Name == "Капля 🌊" && loaded.Current.Appearance.Scale == 1.15 && loaded.Current.ShowPlanBeforeSync && loaded.Current.ShowSyncSummary && !loaded.Current.NotifySuccess && loaded.Current.HistoryRetentionDays == 60, "Roundtrip mismatch");
        foreach (var theme in new[] { Theme.Graphite, Theme.WarmLight })
        {
            await loaded.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = theme, Accent = "Theme" } });
            using var reopened = new SettingsStore(path); await reopened.LoadAsync();
            Require(reopened.Current.Appearance.Theme == theme && reopened.Current.Appearance.Accent == "Theme" &&
                reopened.Current.Pairs.Single().Id == loaded.Current.Pairs.Single().Id, "New theme changed or lost an existing profile");
        }
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":0,\"Appearance\":{\"Theme\":\"FutureTheme\",\"Scale\":-4}}");
        await loaded.LoadAsync(); Require(loaded.Current.SchemaVersion == 1 && loaded.Current.Appearance.Theme == Theme.System && loaded.Current.Appearance.Scale == 1 && !loaded.Current.ShowPlanBeforeSync && !loaded.Current.ShowSyncSummary && loaded.Current.NotifySuccess && loaded.Current.HistoryRetentionDays == 0, "Migration/unknown enum failed");
    });
    await Check("multiple selected folders retain exact names and reject target collisions", () =>
    {
        var a = Path.Combine(temp, "Выбранная папка Я" + new string('a', 100));
        var b = Path.Combine(temp, "English folder 🌊");
        var target = Path.Combine(temp, "Копии");
        var mapped = FolderSelection.Map([a, b], target, true);
        Require(mapped.Count == 2 && mapped[0].Destination == Path.Combine(target, Path.GetFileName(a)) && mapped[1].Source == b, "Names or roots changed");
        Require(FolderSelection.Map([b], target, true)[0].Destination == Path.Combine(target, Path.GetFileName(b)), "Unchecking a folder changed grouping");
        foreach (var sources in new[] { Array.Empty<string>(), new[] { a, Path.Combine(temp, "other", Path.GetFileName(a)) } })
        {
            try { FolderSelection.Map(sources, target, true); throw new Exception("Invalid selection accepted"); }
            catch (ArgumentException) { }
        }
        Require(FolderSelection.Map([a], target, false)[0].Destination == target, "Single-folder target changed");
        return Task.CompletedTask;
    });
    await Check("legacy icons ignored and per-pair USB direction persists independently", async () =>
    {
        var path = Path.Combine(temp, "usb-side.json");
        await File.WriteAllTextAsync(path, "{\"Appearance\":{\"Icon\":\"Glass\"}}");
        using (var store = new SettingsStore(path))
        {
            await store.LoadAsync(); Require(store.RecoveryMessage == null, "Legacy icon broke settings");
            await store.UpdateAsync(s => s with { Pairs = [new() { Source = "A", Destination = "B", UsbSide = UsbSide.Source }, new() { Source = "C", Destination = "D" }] });
        }
        using var reloaded = new SettingsStore(path); await reloaded.LoadAsync();
        Require(reloaded.Current.Pairs[0].UsbSide == UsbSide.Source && reloaded.Current.Pairs[1].UsbSide == UsbSide.Destination, "Pair direction leaked");
        Require(!(await File.ReadAllTextAsync(path)).Contains("\"Icon\""), "Removed icon still exported");
    });
    await Check("bulk USB connection setting preserves bindings, approval and pause", async () =>
    {
        var path = Path.Combine(temp, "bulk-usb.json");
        using var store = new SettingsStore(path);
        var system = Guid.NewGuid();
        var volume = Guid.NewGuid();
        var template = new FolderPair
        {
            Source = Path.Combine(temp, "source"), Destination = Path.Combine(temp, "destination"),
            SourceVolumeId = system, SourceRelativePath = "source",
            UsbId = volume, UsbRelativePath = "destination",
            ApprovedRoots = "approved", WatchChanges = true, IntervalMinutes = 23,
            Mode = SyncMode.Mirror, AllowDeletes = true, LastSuccess = DateTimeOffset.UtcNow
        };
        await store.UpdateAsync(s => s with
        {
            Pairs =
            [
                template,
                template with { Id = Guid.NewGuid(), UsbSide = UsbSide.Source, SourceVolumeId = Guid.NewGuid(), Paused = true },
                template with { Id = Guid.NewGuid(), UsbId = system },
                template with { Id = Guid.NewGuid(), UsbSide = UsbSide.Source, SourceVolumeId = null, ApprovedRoots = null },
                template with { Id = Guid.NewGuid(), UsbId = Guid.Empty },
                template with { Id = Guid.NewGuid(), UsbRelativePath = null },
                template with { Id = Guid.NewGuid(), AutoOnConnect = true }
            ]
        });
        var original = store.Current.Pairs;
        var writes = 0;
        store.Changed += (_, _) => writes++;
        Require(await store.SetAutoOnConnectForPairsAsync(true, null) == (0, 6) && writes == 0,
            "Bulk enable proceeded without identifying the system volume");
        Require(await store.SetAutoOnConnectForPairsAsync(true, system) == (2, 4) && writes == 1,
            "Bulk enable did not save eligible profiles atomically");
        var expected = original.Select((p, index) => index < 2 ? p with { AutoOnConnect = true } : p).ToArray();
        Require(store.Current.Pairs.SequenceEqual(expected), "Bulk enable changed fields other than AutoOnConnect");
        using (var loaded = new SettingsStore(path))
        {
            await loaded.LoadAsync();
            Require(loaded.Current.Pairs.Select(p => p.AutoOnConnect).SequenceEqual(expected.Select(p => p.AutoOnConnect)),
                "Bulk enable did not survive reloading settings");
        }
        Require(await store.SetAutoOnConnectForPairsAsync(false, null) == (3, 0) && writes == 2 &&
            store.Current.Pairs.SequenceEqual(expected.Select(p => p with { AutoOnConnect = false })),
            "Bulk disable changed other profile settings or left automatic connection enabled");
    });
    await Check("corrupt settings preserved", async () =>
    {
        var path = Path.Combine(temp, "broken.json"); await File.WriteAllTextAsync(path, "{broken");
        using var store = new SettingsStore(path); await store.LoadAsync();
        Require(store.RecoveryMessage != null && Directory.GetFiles(temp, "broken.json.recovery-*").Length == 1, "Missing recovery copy");
        Require(await File.ReadAllTextAsync(path) == "{broken", "Original corruption destroyed");
    });
    await Check("rapid updates serialize; subscribers survive GC and unsubscribe", async () =>
    {
        using var store = new SettingsStore(Path.Combine(temp, "rapid.json")); var events = 0;
        EventHandler<AppSettings> handler = (_, _) => Interlocked.Increment(ref events); store.Changed += handler;
        GC.Collect(); GC.WaitForPendingFinalizers();
        await Task.WhenAll(Enumerable.Range(0, 25).Select(i => store.UpdateAsync(s => s with { Pairs = [.. s.Pairs, new() { Name = i.ToString() }] })));
        Require(store.Current.Pairs.Count == 25 && events == 25, "Lost update or observer");
        store.Changed -= handler; await store.UpdateAsync(s => s with { NotifySuccess = false }); Require(events == 25, "Observer not removed");
        Require(!Directory.GetFiles(temp, "*.tmp").Any(), "Staging settings leaked");
    });
    await Check("failed save does not publish new state", async () =>
    {
        var blocked = Path.Combine(temp, "not-a-directory"); await File.WriteAllTextAsync(blocked, "x");
        using var store = new SettingsStore(Path.Combine(blocked, "settings.json"));
        try { await store.UpdateAsync(s => s with { NotifySuccess = false }); throw new Exception("Expected write failure"); }
        catch (IOException) { }
        Require(store.Current.NotifySuccess, "Unpersisted state published");
    });
    await Check("queued settings are saved in submission order even after a failure", async () =>
    {
        var path = Path.Combine(temp, "ordered.json");
        using var store = new SettingsStore(path);
        var observed = new List<bool>();
        store.Changed += (_, settings) => observed.Add(settings.ShowPlanBeforeSync);
        ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
        ThreadPool.GetMaxThreads(out var maxWorkers, out var maxIo);
        try
        {
            Require(ThreadPool.SetMinThreads(1, minIo) && ThreadPool.SetMaxThreads(1, maxIo), "Could not configure one worker for the ordering test");
            await Task.Run(async () =>
            {
                var first = store.UpdateAsync(s => s with { ShowPlanBeforeSync = true });
                var failed = store.UpdateAsync(_ => throw new IOException("Intentional queued write failure"));
                var last = store.UpdateAsync(s => s with { ShowPlanBeforeSync = false });
                try { await failed; throw new Exception("Queued failure was not reported"); }
                catch (IOException ex) when (ex.Message == "Intentional queued write failure") { }
                await Task.WhenAll(first, last);
            });
        }
        finally
        {
            ThreadPool.SetMaxThreads(maxWorkers, maxIo);
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }
        using var reloaded = new SettingsStore(path);
        await reloaded.LoadAsync();
        Require(observed.SequenceEqual(new[] { true, false }) && !reloaded.Current.ShowPlanBeforeSync,
            "Queued settings were saved out of order or a failed predecessor blocked a later save");
    });
    await Check("folder groups use common destination and stable volume identity without disk access", () =>
    {
        var volume = Guid.NewGuid();
        var a = new FolderPair { Source = @"C:\Work", Destination = @"F:\Копии\Work", UsbId = volume, UsbRelativePath = @"Копии\Work" };
        var b = a with { Id = Guid.NewGuid(), Source = @"D:\Other", Destination = @"G:\Копии\Other", UsbRelativePath = @"Копии\Other" };
        Require(FolderGrouping.Describe(a).Key == FolderGrouping.Describe(b).Key, "Drive letter change split a common destination");
        Require(FolderGrouping.Describe(a).Path == @"F:\Копии", "Exact displayed parent changed");
        Require(FolderGrouping.Describe(b with { UsbId = Guid.NewGuid() }).Key != FolderGrouping.Describe(a).Key, "Different volumes grouped together");
        Require(FolderGrouping.Parent(@"F:\Work") == @"F:\" && FolderGrouping.Parent(@"\\server\share\copy\folder") == @"\\server\share\copy", "Drive/UNC parent malformed");
        var added = FolderSelection.Accumulate([Path.Combine(temp, "one", "A")], [Path.Combine(temp, "two", "B"), Path.Combine(temp, "one", "A")]);
        Require(added.Count == 2, "Adding folders from different locations lost the selection or duplicated it");
        return Task.CompletedTask;
    });
    await Check("view preferences persist without altering profiles and profile removal keeps files/history", async () =>
    {
        var a = Path.Combine(temp, "remove-A"); var b = Path.Combine(temp, "remove-B"); Directory.CreateDirectory(a); Directory.CreateDirectory(b);
        var fileA = Path.Combine(a, "keep.txt"); var fileB = Path.Combine(b, "keep.txt"); var history = Path.Combine(temp, "keep-history.json");
        await File.WriteAllTextAsync(fileA, "A"); await File.WriteAllTextAsync(fileB, "B"); await File.WriteAllTextAsync(history, "history");
        var path = Path.Combine(temp, "list-view.json");
        using var store = new SettingsStore(path); var first = new FolderPair { Source = a, Destination = b, ApprovedRoots = "approved" }; var second = first with { Id = Guid.NewGuid() };
        await store.UpdateAsync(s => s with { Pairs = [first, second] }); var profiles = store.Current.Pairs;
        await store.UpdateAsync(s => s with { CompactPairs = false, GroupPairs = false });
        Require(ReferenceEquals(store.Current.Pairs, profiles) && store.Current.Pairs[0].ApprovedRoots == "approved", "View settings changed synchronization profiles");
        await store.RemovePairsAsync([first.Id]);
        Require(store.Current.Pairs.Count == 1 && store.Current.Pairs[0].Id == second.Id, "Removing one profile affected another");
        Require(await File.ReadAllTextAsync(fileA) == "A" && await File.ReadAllTextAsync(fileB) == "B" && await File.ReadAllTextAsync(history) == "history", "Removing a profile deleted files/history");
        using var loaded = new SettingsStore(path); await loaded.LoadAsync(); Require(!loaded.Current.CompactPairs && !loaded.Current.GroupPairs, "View preferences did not persist");
        await store.UpdateAsync(s => s with
        { CompactPairs = true, MiniPairs = true, ArchiveSmallFiles = false, ArchiveMinimumFiles = 450, ArchiveMinimumMiB = 12 });
        await loaded.LoadAsync();
        Require(loaded.Current.CompactPairs && loaded.Current.MiniPairs && !loaded.Current.ArchiveSmallFiles &&
            loaded.Current.ArchiveMinimumFiles == 450 && loaded.Current.ArchiveMinimumMiB == 12, "Mini or archive preferences did not persist");
    });
    await ComparisonChecks.Run(Check, Require, temp);
    await ExecutionChecks.Run(Check, Require, temp);
    await ArchiveChecks.Run(Check, Require, temp);
    await PairActionChecks.Run(Check, Require, temp);
    await TwoWayChecks.Run(Check, Require, temp);
    await BoundaryChecks.Run(Check, Require, temp);
    await PolicyAndFaultChecks.Run(Check, Require, temp);
    await ExclusionSafetyChecks.Run(Check, Require, temp);
    await HardeningChecks.Run(Check, Require, temp);
}
finally { Directory.Delete(temp, true); }
Console.WriteLine($"{count - failures}/{count} passed");
return failures == 0 ? 0 : 1;
