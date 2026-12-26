using Sinh.Core;

internal static class ExecutionChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> check, Action<bool, string> require, string temp)
    {
        (string A, string B, string Data) Roots()
        {
            var root = Path.Combine(temp, Guid.NewGuid().ToString("N")); var a = Path.Combine(root, "A"); var b = Path.Combine(root, "B"); var data = Path.Combine(root, "data"); Directory.CreateDirectory(a); Directory.CreateDirectory(b); return (a, b, data);
        }
        await check("mixed mirror progress counts only committed copies across throttled reports", async () =>
        {
            var (a, b, data) = Roots();
            Directory.CreateDirectory(Path.Combine(a, "empty"));
            await File.WriteAllTextAsync(Path.Combine(a, "update"), "new revision");
            await File.WriteAllTextAsync(Path.Combine(b, "update"), "old");
            await File.WriteAllTextAsync(Path.Combine(b, "extra"), "remove");
            await File.WriteAllTextAsync(Path.Combine(a, "add"), "new");
            var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b, SyncMode.Mirror, true));
            var reports = new List<SyncProgress>();
            await new SyncExecutor(new(data)).ApplyAsync(plan, progress: new CallbackProgress<SyncProgress>(reports.Add));
            var applied = reports.Where(p => p.Stage == "Применение").ToList();
            require(applied.First().Completed == 1 && applied.Last().Completed == plan.Operations.Count &&
                applied.Last().CompletedCopies == 2, "Missing first or last copy count");
            foreach (var report in applied)
                require(report.CompletedCopies == plan.Operations.Take((int)report.Completed).Count(o => o.Kind == OperationKind.CopyFile),
                    "A directory or deletion affected the copy count");
            require(reports.All(p => p.Stage == "Применение" || p.CompletedCopies == null), "Byte reports included file counts");
        });
        await check("verified copy; empty dirs; history restore; idempotent repeat", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(a, "empty")); await File.WriteAllTextAsync(Path.Combine(a, "🌊.txt"), "new"); await File.WriteAllTextAsync(Path.Combine(b, "🌊.txt"), "old"); await File.WriteAllTextAsync(Path.Combine(b, "extra.txt"), "keep");
            var request = new SyncRequest(Guid.NewGuid(), a, b); var store = new StateStore(data); var executor = new SyncExecutor(store); var plan = await new ComparisonService().CompareAsync(request);
            await executor.ApplyAsync(plan); require(await File.ReadAllTextAsync(Path.Combine(b, "🌊.txt")) == "new", "Copy mismatch"); require(File.Exists(Path.Combine(b, "extra.txt")) && Directory.Exists(Path.Combine(b, "empty")), "Extra/empty dir lost");
            var baseline = await store.LoadAsync(request.PairId); require(baseline != null, "Missing baseline"); require((await new ComparisonService().CompareAsync(request, baseline)).Operations.Count == 0, "Repeat not idempotent");
            var history = new HistoryStore(data); var versions = await history.ListAsync(request.PairId); require(versions.Count == 1, "Old version not archived"); await history.RestoreAsync(versions[0], [a, b], 1L << 30); require(await File.ReadAllTextAsync(Path.Combine(b, "🌊.txt")) == "old", "Restore mismatch"); require((await history.ListAsync(request.PairId)).Count == 2, "Restore overwrote current version without archive");
        });
        await check("a reversed application atomically saves the approved baseline orientation", async () =>
        {
            var (a, b, data) = Roots();
            var aFile = Path.Combine(a, "report.txt");
            var bFile = Path.Combine(b, "report.txt");
            var request = new SyncRequest(Guid.NewGuid(), a, b, SourceIdentity: "test:A", DestinationIdentity: "test:B");
            var comparison = new ComparisonService();
            var store = new StateStore(data);
            var executor = new SyncExecutor(store);
            await File.WriteAllTextAsync(aFile, "initial saved version");
            var original = await executor.ApplyAsync(await comparison.CompareAsync(request));
            await File.WriteAllTextAsync(bFile, "edit from B");
            require((await comparison.CompareAsync(request, original)).DestinationChanged, "Initial B edit was not detected");

            var reversePlan = await comparison.CompareAsync(request.ReverseDirection());
            var reversedRun = await executor.ApplyAsync(reversePlan, new() { ReverseBaseline = true });
            var persisted = await store.LoadAsync(request.PairId);
            require(await File.ReadAllTextAsync(aFile) == "edit from B" && persisted != null && persisted.Fingerprint == original.Fingerprint &&
                persisted.Source.Root == original.Source.Root && persisted.Destination.Root == original.Destination.Root &&
                persisted.RunId == reversedRun.RunId, "Applying B-to-A saved an intermediate reversed baseline");

            await File.WriteAllTextAsync(bFile, "new edit from B");
            require((await comparison.CompareAsync(request, persisted)).DestinationChanged, "A subsequent change on B was not protected");
        });
        await check("stale plan rejected before mutation", async () =>
        {
            var (a, b, data) = Roots(); await File.WriteAllTextAsync(Path.Combine(a, "f"), "new"); await File.WriteAllTextAsync(Path.Combine(b, "f"), "old"); var request = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(request);
            await File.WriteAllTextAsync(Path.Combine(b, "f"), "edited after comparison"); var failed = false; try { await new SyncExecutor(new(data)).ApplyAsync(plan); } catch (IOException) { failed = true; }
            require(failed && await File.ReadAllTextAsync(Path.Combine(b, "f")) == "edited after comparison", "Stale plan applied"); require(await new StateStore(data).LoadAsync(request.PairId) == null, "Failed run advanced baseline");
        });
        await check("open shared Office document copies saved revisions and ignores changing lock files", async () =>
        {
            var (a, b, data) = Roots();
            var source = Path.Combine(a, "work.xlsx");
            var target = Path.Combine(b, "work.xlsx");
            await File.WriteAllTextAsync(source, "saved");
            var request = new SyncRequest(Guid.NewGuid(), a, b);
            var store = new StateStore(data);
            var comparison = new ComparisonService();
            var executor = new SyncExecutor(store);
            await using var editor = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var plan = await comparison.CompareAsync(request);
            await File.WriteAllTextAsync(Path.Combine(a, "~$work.xlsx"), "open");
            var state = await executor.ApplyAsync(plan);
            require(await File.ReadAllTextAsync(target) == "saved" && !File.Exists(Path.Combine(b, "~$work.xlsx")), "Open document or Office lock copy failed");
            editor.SetLength(0);
            await editor.WriteAsync("later save"u8.ToArray());
            editor.Flush(true);
            await executor.ApplyAsync(await comparison.CompareAsync(request, state));
            require(await File.ReadAllTextAsync(target) == "later save" && editor.CanWrite, "Saved changes were not copied while editor remained open");
            var updated = (await store.LoadAsync(request.PairId))!;
            var copiedLock = new Entry("~$work.xlsx", false, 4, "legacy", DateTime.UtcNow);
            var legacy = updated with { Destination = TreeSnapshot.Create(b, updated.Destination.Entries.Values.Append(copiedLock)) };
            var afterUpgrade = await comparison.CompareAsync(request, legacy);
            require(!afterUpgrade.DestinationChanged && afterUpgrade.Operations.Count == 0, "Previous baseline's Office lock was mistaken for a destination edit");
        });
        await check("exclusive Office lock leaves the last destination revision intact", async () =>
        {
            var (a, b, data) = Roots();
            var source = Path.Combine(a, "work.docx");
            var target = Path.Combine(b, "work.docx");
            await File.WriteAllTextAsync(source, "new");
            await File.WriteAllTextAsync(target, "old");
            var request = new SyncRequest(Guid.NewGuid(), a, b);
            var plan = await new ComparisonService().CompareAsync(request);
            var store = new StateStore(data);
            await using var editor = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            IOException? failure = null;
            try { await new SyncExecutor(store).ApplyAsync(plan); }
            catch (IOException ex) { failure = ex; }
            require(failure != null && await File.ReadAllTextAsync(target) == "old" && await store.LoadAsync(request.PairId) == null, "Exclusive lock did not stop safely");
            if (OperatingSystem.IsWindows()) require(failure!.Message.Contains("заблокировала чтение") && failure.Message.Contains(source), "Sharing violation missing clear diagnostic");
        });
        await check("plan calculates recursive directory and file sizes with exclusions", async () =>
        {
            var (a, b, _) = Roots();
            Directory.CreateDirectory(Path.Combine(a, "new", "nested"));
            Directory.CreateDirectory(Path.Combine(b, "old", "nested"));
            await File.WriteAllBytesAsync(Path.Combine(a, "new", "nested", "good.xlsx"), new byte[1234]);
            await File.WriteAllBytesAsync(Path.Combine(a, "new", "excluded.bin"), new byte[3333]);
            await File.WriteAllBytesAsync(Path.Combine(b, "old", "nested", "good.pdf"), new byte[4321]);
            var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b, SyncMode.Mirror, true, ["*.bin"]));
            require(plan.SourceBytes == 1234 && plan.DestinationBytes == 4321 && plan.CopyBytes == 1234, "Pair or copy totals are wrong");
            require(plan.Operations.Where(o => o.Kind == OperationKind.CreateDirectory).Count(o => o.DisplayBytes == 1234) == 2 &&
                plan.Operations.Where(o => o.Kind == OperationKind.DeleteDirectory).Count(o => o.DisplayBytes == 4321) == 2 &&
                plan.Operations.Single(o => o.Kind == OperationKind.DeleteFile).DisplayBytes == 4321, "Recursive folder sizes or deleted file size are wrong");
        });
        await check("cancel during large copy preserves original", async () =>
        {
            var (a, b, data) = Roots(); var ap = Path.Combine(a, "large.bin"); await File.WriteAllBytesAsync(ap, new byte[8 * 1024 * 1024]); await File.WriteAllTextAsync(Path.Combine(b, "large.bin"), "old"); var r = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(r);
            using var cts = new CancellationTokenSource(); var progress = new CallbackProgress<SyncProgress>(p => { if (p.Stage == "Копирование" && p.Completed > 0) cts.Cancel(); }); var cancelled = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(SpeedLimitMiB: 4), progress, cts.Token); } catch (OperationCanceledException) { cancelled = true; }
            require(cancelled, "Cancellation ignored"); require(await File.ReadAllTextAsync(Path.Combine(b, "large.bin")) == "old", "Cancelled copy damaged original"); require(!Directory.GetFiles(b, "*.tmp").Any(), "Temporary destination left behind");
        });
        await check("one-way backup streams to destination without a second full local payload", async () =>
        {
            var (a, b, data) = Roots(); await File.WriteAllBytesAsync(Path.Combine(a, "large.bin"), new byte[2 * 1024 * 1024]);
            var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b)); var observed = false;
            var progress = new CallbackProgress<SyncProgress>(p =>
            {
                if (p.Stage != "Копирование" || p.Completed <= 0) return;
                observed = true;
                require(!Directory.EnumerateFiles(Path.Combine(data, "work"), "*.data", SearchOption.AllDirectories).Any(), "One-way backup staged another full payload on the PC");
            });
            var result = await new SyncExecutor(new(data)).ApplyAsync(plan, new(SpeedLimitMiB: 4), progress);
            require(observed && result.Source.SameContent(result.Destination), "Streaming backup integrity failed");
        });
        await check("case rename stages only mutable USB extras and streams unchanged source root", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(a, "Folder")); Directory.CreateDirectory(Path.Combine(b, "folder"));
            await File.WriteAllBytesAsync(Path.Combine(a, "Folder", "big.bin"), new byte[2 * 1024 * 1024]); await File.WriteAllTextAsync(Path.Combine(b, "folder", "extra.txt"), "USB extra");
            var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b)); var observed = false;
            var progress = new CallbackProgress<SyncProgress>(p =>
            {
                if (p.Stage != "Копирование" || p.Completed <= 0) return; observed = true;
                var staged = Directory.EnumerateFiles(Path.Combine(data, "work"), "*.data", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);
                require(staged < 1024, "Read-only source root was duplicated while preserving USB extras");
            });
            await new SyncExecutor(new(data)).ApplyAsync(plan, new(SpeedLimitMiB: 4), progress);
            require(observed && await File.ReadAllTextAsync(Path.Combine(b, "Folder", "extra.txt")) == "USB extra" && new FileInfo(Path.Combine(b, "Folder", "big.bin")).Length == 2 * 1024 * 1024, "Case rename lost source or USB extra data");
        });
        await check("cancelled case rename keeps unique USB extras recoverable even when history is disabled", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(a, "Folder")); Directory.CreateDirectory(Path.Combine(b, "folder")); var original = Path.Combine(b, "folder", "unique.txt"); await File.WriteAllTextAsync(original, "unique USB data");
            var version = await TreeScanner.ReadFileAsync(original, Path.Combine("folder", "unique.txt")); var request = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(request); using var cts = new CancellationTokenSource(); var cancelled = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(History: false), new CallbackProgress<SyncProgress>(p => { if (p.Stage == "Применение" && p.Completed >= 1) cts.Cancel(); }), cts.Token); } catch (OperationCanceledException) { cancelled = true; }
            var visible = await new TreeScanner().ScanAsync(b); var versions = await new HistoryStore(data).ListAsync(request.PairId);
            require(cancelled && (visible.Entries.Values.Any(e => e.SameContent(version)) || versions.Any(e => e.Version.SameContent(version))), "Cancellation lost the only USB extra version while history was disabled");
            var safety = versions.Single(e => e.Version.SameContent(version)); require(safety.SafetyCopy, "Interrupted transfer not labelled as a safety copy");
            var history = new HistoryStore(data); await history.RestoreAsync(safety, [a, b], 1L << 30);
            require(await File.ReadAllTextAsync(original) == "unique USB data", "Safety copy cannot restore the unique version");
            await history.DeleteAsync(safety);
            await new SyncExecutor(new(data)).ApplyAsync(await new ComparisonService().CompareAsync(request), new(History: false));
            require(await File.ReadAllTextAsync(Path.Combine(b, "Folder", "unique.txt")) == "unique USB data" && (await history.ListAsync(request.PairId)).Count == 0, "Successful transfer did not retain data or clean its temporary safety copy");
        });
        await check("full safety area stops a destructive rename even with optional history disabled", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(a, "Folder")); Directory.CreateDirectory(Path.Combine(b, "folder")); var original = Path.Combine(b, "folder", "unique.txt"); await File.WriteAllTextAsync(original, "unique USB data"); var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b)); var refused = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(History: false, HistoryLimitBytes: 1)); } catch (IOException) { refused = true; }
            require(refused && await File.ReadAllTextAsync(original) == "unique USB data", "Safety quota allowed the only original to be deleted");
        });
        await check("history limit stops replacement without loss", async () =>
        {
            var (a, b, data) = Roots(); await File.WriteAllTextAsync(Path.Combine(a, "f"), "new"); await File.WriteAllTextAsync(Path.Combine(b, "f"), "old version"); var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b)); var failed = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(HistoryLimitBytes: 1)); } catch (IOException) { failed = true; }
            require(failed && await File.ReadAllTextAsync(Path.Combine(b, "f")) == "old version", "History overflow damaged original");
        });
        await check("history reports projected capacity before replacing a file", async () =>
        {
            var (a, b, data) = Roots();
            await File.WriteAllTextAsync(Path.Combine(a, "f"), "new");
            var target = Path.Combine(b, "f");
            await File.WriteAllTextAsync(target, "1234567890");
            var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b));
            HistoryCapacity? report = null;
            var calledBeforeWrite = false;
            var progress = new CallbackProgress<HistoryCapacity>(capacity =>
            {
                report = capacity;
                calledBeforeWrite = File.ReadAllText(target) == "1234567890";
            });
            await new SyncExecutor(new(data)).ApplyAsync(plan, new(HistoryLimitBytes: 11) { HistoryCapacityProgress = progress });
            require(calledBeforeWrite && report is { NearLimit: true, WouldExceed: false, UsedBytes: 0, IncomingBytes: 10 },
                "Projected warning was missing, late or miscalculated");
            require(new HistoryCapacity(85, 100).NearLimit && !new HistoryCapacity(84, 100).NearLimit &&
                !new HistoryCapacity(85, 100, 15).WouldExceed && new HistoryCapacity(85, 100, 16).WouldExceed,
                "History warning and quota boundaries disagree");
        });
        await check("concurrent pairs enforce one shared history quota", async () =>
        {
            var (firstSource, firstDestination, data) = Roots();
            var (secondSource, secondDestination, _) = Roots();
            using var preflight = new Barrier(2);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var state = new StateStore(data);
            var pairs = new[] { (firstSource, firstDestination), (secondSource, secondDestination) };
            var jobs = pairs.Select(pair => Task.Run(async () =>
            {
                var (from, to) = pair;
                var target = Path.Combine(to, "report.txt");
                var original = new string('o', 75);
                await File.WriteAllTextAsync(target, original, timeout.Token);
                await File.WriteAllTextAsync(Path.Combine(from, "report.txt"), new string('n', 75), timeout.Token);
                var request = new SyncRequest(Guid.NewGuid(), from, to);
                var plan = await new ComparisonService().CompareAsync(request, cancellationToken: timeout.Token);
                var options = new ExecutionOptions(HistoryLimitBytes: 100)
                {
                    HistoryCapacityProgress = new CallbackProgress<HistoryCapacity>(capacity =>
                    {
                        require(capacity.UsedBytes == 0, "The independent preflights did not overlap");
                        preflight.SignalAndWait(timeout.Token);
                    })
                };
                try
                {
                    await new SyncExecutor(state).ApplyAsync(plan, options, token: timeout.Token);
                    return true;
                }
                catch (IOException ex) when (ex.Message.StartsWith("История заполнена", StringComparison.Ordinal))
                {
                    require(await File.ReadAllTextAsync(target, timeout.Token) == original &&
                        await state.LoadAsync(request.PairId, timeout.Token) == null,
                        "Quota refusal changed the destination or baseline");
                    return false;
                }
            }, timeout.Token));
            var results = await Task.WhenAll(jobs);
            var history = new HistoryStore(data);
            require(results.Count(success => success) == 1 && history.GetCapacity(100).UsedBytes == 75,
                "Concurrent archives exceeded the shared limit");

            var file = Path.Combine(firstSource, "report.txt");
            var version = await TreeScanner.ReadFileAsync(file, "report.txt", timeout.Token);
            var lockPath = Path.Combine(data, "locks", "history.lock");
            using (var heldLease = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
            {
                try
                {
                    await history.ArchiveAsync(Guid.NewGuid(), file, version, 1000, cancel.Token);
                    throw new InvalidOperationException("The archive writer bypassed an active history lease");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            }
            require(history.GetCapacity(100).UsedBytes == 75, "Cancelling while waiting for the lease changed the archive");
        });
        await check("opt-in retention frees quota and preserves safety, active and recent versions", async () =>
        {
            var (a, b, data) = Roots();
            var request = new SyncRequest(Guid.NewGuid(), a, b);
            var comparison = new ComparisonService();
            var executor = new SyncExecutor(new(data));
            var oldFile = Path.Combine(b, "f");
            await File.WriteAllTextAsync(Path.Combine(a, "f"), "next");
            await File.WriteAllTextAsync(oldFile, "previous");
            var version = await TreeScanner.ReadFileAsync(oldFile, "f");
            var history = new HistoryStore(data);
            var activeRun = Guid.NewGuid();
            var otherPair = Guid.NewGuid();
            var expired = await history.ArchiveAsync(otherPair, oldFile, version, 100, default);
            var safety = await history.ArchiveAsync(request.PairId, oldFile, version, 100, default, safetyCopy: true);
            var active = await history.ArchiveAsync(request.PairId, oldFile, version, 100, default, runId: activeRun);
            var recent = await history.ArchiveAsync(request.PairId, oldFile, version, 100, default);
            foreach (var entry in new[] { expired, safety, active })
                await File.WriteAllTextAsync(Path.ChangeExtension(entry.ArchivePath, ".json"),
                    System.Text.Json.JsonSerializer.Serialize(entry with { CreatedAt = DateTimeOffset.UtcNow.AddDays(-45) }));
            var journal = Path.Combine(data, "journal", "active", activeRun.ToString("N") + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            await File.WriteAllTextAsync(journal, System.Text.Json.JsonSerializer.Serialize(new JournalState(request.PairId, a, b, "Применение", 0, 1, null)));
            var plan = await comparison.CompareAsync(request);
            try
            {
                await executor.ApplyAsync(plan, new(HistoryLimitBytes: 32));
                throw new Exception("Default retention made space without permission");
            }
            catch (IOException ex) when (ex.Message.StartsWith("История заполнена")) { }
            require(File.Exists(expired.ArchivePath) && await File.ReadAllTextAsync(oldFile) == "previous", "Disabled retention deleted data");
            await executor.ApplyAsync(plan, new(HistoryLimitBytes: 32) { HistoryRetentionDays = 30 });
            require(await File.ReadAllTextAsync(oldFile) == "next" && !File.Exists(expired.ArchivePath) &&
                !File.Exists(Path.ChangeExtension(expired.ArchivePath, ".json")) &&
                new[] { safety, active, recent }.All(entry => File.Exists(entry.ArchivePath)),
                "Retention deleted protected versions or failed to free space");
            require(history.GetCapacity(32).UsedBytes == 32, "Quota usage disagrees with retained archives");
        });
        await check("case aliases cannot bypass type replacement permissions or concrete review", async () =>
        {
            var (a, b, data) = Roots(); await File.WriteAllTextAsync(Path.Combine(a, "ITEM"), "source file"); Directory.CreateDirectory(Path.Combine(b, "item")); await File.WriteAllTextAsync(Path.Combine(b, "item", "old.txt"), "old child"); await File.WriteAllTextAsync(Path.Combine(b, "item-other.txt"), "unrelated sibling");
            var request = new SyncRequest(Guid.NewGuid(), a, b); var refused = false; try { await new ComparisonService().CompareAsync(request); } catch (IOException) { refused = true; }
            require(refused && File.Exists(Path.Combine(b, "item", "old.txt")), "Case alias bypassed disabled deletions");
            request = request with { AllowDeletes = true }; var plan = await new ComparisonService().CompareAsync(request);
            require(plan.Conflicts.Count > 0 && PlanReviewPolicy.RequiresReview(plan, true, plan.Fingerprint), "Structural replacement did not require a concrete plan");
            await new SyncExecutor(new(data)).ApplyAsync(plan, new(History: false));
            require(await File.ReadAllTextAsync(Path.Combine(b, "ITEM")) == "source file" && await File.ReadAllTextAsync(Path.Combine(b, "item-other.txt")) == "unrelated sibling", "Type replacement retained invalid descendants or changed an unrelated sibling");
        });
        await check("mirror removes with recoverable file versions", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(b, "obsolete")); await File.WriteAllTextAsync(Path.Combine(b, "obsolete", "old"), "recover me"); var r = new SyncRequest(Guid.NewGuid(), a, b, SyncMode.Mirror, true);
            await new SyncExecutor(new(data)).ApplyAsync(await new ComparisonService().CompareAsync(r)); require(!Directory.Exists(Path.Combine(b, "obsolete")), "Mirror did not remove directory"); require((await new HistoryStore(data).ListAsync(r.PairId)).Count == 1, "Deleted file not archived");
        });
        await check("case-only rename preserves exact spelling and content", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(a, "Folder")); Directory.CreateDirectory(Path.Combine(b, "folder")); await File.WriteAllTextAsync(Path.Combine(a, "Folder", "Note.TXT"), "same"); await File.WriteAllTextAsync(Path.Combine(b, "folder", "note.txt"), "same"); var r = new SyncRequest(Guid.NewGuid(), a, b);
            await new SyncExecutor(new(data)).ApplyAsync(await new ComparisonService().CompareAsync(r)); var actual = await new TreeScanner().ScanAsync(b); require(actual.Entries.ContainsKey(Path.Combine("Folder", "Note.TXT")), "Exact case lost"); require(!actual.Entries.ContainsKey("folder"), "Old casing survived");
        });
        await check("file-directory type replacement is explicit and recoverable", async () =>
        {
            var (a, b, data) = Roots(); Directory.CreateDirectory(Path.Combine(a, "item")); await File.WriteAllTextAsync(Path.Combine(a, "item", "child"), "new"); await File.WriteAllTextAsync(Path.Combine(b, "item"), "old file"); var r = new SyncRequest(Guid.NewGuid(), a, b, SyncMode.Mirror, true);
            await new SyncExecutor(new(data)).ApplyAsync(await new ComparisonService().CompareAsync(r)); require(File.Exists(Path.Combine(b, "item", "child")), "Type replacement failed"); require((await new HistoryStore(data).ListAsync(r.PairId)).Count == 1, "Replaced file lost");
        });
        await check("source content changes after planning abort before writes", async () =>
        {
            var (a, b, data) = Roots(); await File.WriteAllBytesAsync(Path.Combine(a, "f"), new byte[2 * 1024 * 1024]); await File.WriteAllTextAsync(Path.Combine(b, "f"), "old"); var r = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(r);
            await File.WriteAllBytesAsync(Path.Combine(a, "f"), new byte[1]); var failed = false; try { await new SyncExecutor(new(data)).ApplyAsync(plan); } catch (IOException) { failed = true; }
            require(failed && await File.ReadAllTextAsync(Path.Combine(b, "f")) == "old", "Changed source overwritten destination");
        });
        await check("source modification during transfer is blocked or detected before destination writes", async () =>
        {
            var (a, b, data) = Roots(); var source = Path.Combine(a, "changing.bin"); var target = Path.Combine(b, "changing.bin");
            await File.WriteAllBytesAsync(source, new byte[2 * 1024 * 1024]); await File.WriteAllTextAsync(target, "original");
            var request = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(request);
            var attempted = false; var blocked = false; var failed = false;
            var progress = new CallbackProgress<SyncProgress>(p =>
            {
                if (attempted || p.Stage != "Копирование" && p.Stage != "Подготовка копии") return;
                attempted = true;
                try { using var edit = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); edit.Position = edit.Length - 1; edit.WriteByte(1); edit.Flush(true); }
                catch (IOException) { blocked = true; }
            });
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(SpeedLimitMiB: 4), progress); } catch (IOException) { failed = true; }
            require(attempted, "Mutation was not attempted during transfer");
            require(blocked || failed, "Changed source was silently accepted");
            if (!blocked) require(await File.ReadAllTextAsync(target) == "original" && await new StateStore(data).LoadAsync(request.PairId) == null, "Changed source modified destination or baseline");
        });
        await check("crash journal recovery only cleans recorded temporary file", async () =>
        {
            var (a, b, data) = Roots();
            var folder = Directory.CreateDirectory(Path.Combine(data, "journal")).FullName;
            var ordinary = Path.Combine(b, ".sinh-user-report.tmp");
            await File.WriteAllTextAsync(ordinary, "keep");
            var state = new JournalState(Guid.NewGuid(), a, b, "Применение", 0, 1, ordinary);
            await File.WriteAllTextAsync(Path.Combine(folder, "bad-owned.json"), System.Text.Json.JsonSerializer.Serialize(state));
            var expected = new[] { ".sinh-", ".sinh-restore-", ".sinh-package-" }.Select(
                prefix => Path.Combine(b, prefix + Guid.NewGuid().ToString("N") + ".tmp")).ToArray();
            for (var index = 0; index < expected.Length; index++)
            {
                var temp = expected[index];
                await File.WriteAllTextAsync(temp, "partial");
                var journal = index == 2
                    ? state with { TemporaryPath = null, TemporaryOwned = false, PackagePath = temp, PackageOwned = true }
                    : state with { TemporaryPath = temp };
                await File.WriteAllTextAsync(Path.Combine(folder, $"crash-{index}.json"), System.Text.Json.JsonSerializer.Serialize(journal));
            }
            var engine = new SyncExecutor(new(data));
            require(await engine.RecoverAsync() == expected.Length && expected.All(path => !File.Exists(path)),
                "Recovery did not remove an application-owned copy, restore or package");
            require(await File.ReadAllTextAsync(ordinary) == "keep" && engine.RecoveryWarnings.Count == 1 &&
                Directory.GetFiles(folder, "bad-owned.json.corrupt-*").Length == 1,
                "Recovery deleted an ordinary file or discarded the invalid journal");
        });
    }
    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
