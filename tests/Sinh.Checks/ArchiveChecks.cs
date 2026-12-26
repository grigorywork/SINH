using System.IO.Compression;
using Sinh.Core;

internal static class ArchiveChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> check, Action<bool, string> require, string temp)
    {
        (string A, string B, StateStore Store) Setup()
        {
            var root = Path.Combine(temp, Guid.NewGuid().ToString("N"));
            var a = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
            return (a, b, new(Path.Combine(root, "data")));
        }

        static string[] Packages(string root) => Directory.GetFiles(root, ".sinh-package-*.tmp");

        await check("300 small Excel files use ZIP; large PDF direct; mirror history and restore", async () =>
        {
            var (a, b, store) = Setup();
            var folder = Directory.CreateDirectory(Path.Combine(a, "ПТО")).FullName;
            var target = Directory.CreateDirectory(Path.Combine(b, "ПТО")).FullName;
            var payload = new byte[30 * 1024];
            for (var i = 0; i < 300; i++)
            {
                BitConverter.TryWriteBytes(payload, i);
                await File.WriteAllBytesAsync(Path.Combine(folder, $"{i:D3}.xlsx"), payload);
            }
            await File.WriteAllBytesAsync(Path.Combine(folder, "чертёж.pdf"), new byte[2 * 1024 * 1024]);
            await File.WriteAllTextAsync(Path.Combine(folder, "~$000.xlsx"), "office owner");
            await File.WriteAllTextAsync(Path.Combine(folder, "ignored.bin"), "excluded");
            var old = Path.Combine(target, "000.xlsx");
            await File.WriteAllTextAsync(old, "previous revision");
            await File.WriteAllTextAsync(Path.Combine(b, "old.txt"), "removed by mirror");
            var request = new SyncRequest(Guid.NewGuid(), a, b, SyncMode.Mirror, true, ["*.bin"]);
            var plan = await new ComparisonService().CompareAsync(request);
            require(plan.SourceBytes == 300L * payload.Length + 2 * 1024 * 1024 &&
                plan.DestinationBytes == "previous revision".Length + "removed by mirror".Length, "Pair size includes excluded files");
            var observed = false;
            int? completedCopies = null;
            var progress = new InlineProgress(p =>
            {
                if (p.Stage != "Применение") return;
                completedCopies = p.CompletedCopies;
                if (observed) return;
                using var package = ZipFile.OpenRead(Packages(b).Single());
                require(package.Entries.Count == 300 && package.Entries.All(e => e.Length == payload.Length), "Large PDF or exclusions entered the package");
                observed = true;
            });
            var result = await new SyncExecutor(store).ApplyAsync(plan, new(Archive: new()), progress);
            require(completedCopies == 301, "Packed Excel and direct PDF copies were not counted exactly once");
            require(observed && result.Source.SameContent(result.Destination) && Packages(b).Length == 0 &&
                !File.Exists(Path.Combine(target, "~$000.xlsx")) && !File.Exists(Path.Combine(b, "old.txt")), "Mirror ZIP did not leave an ordinary, clean folder");
            var history = new HistoryStore(store.DirectoryPath);
            var prior = (await history.ListAsync(request.PairId)).Single(e => e.OriginalPath == old);
            await history.RestoreAsync(prior, [a, b], 1L << 30);
            require(await File.ReadAllTextAsync(old) == "previous revision", "Packaged replacement could not be restored");
        });

        if (OperatingSystem.IsWindows()) await check("archive transfer works through the stable Windows volume paths used by the app", async () =>
        {
            var (a, b, store) = Setup();
            await File.WriteAllTextAsync(Path.Combine(a, "work.xlsx"), "saved");
            var source = PathRules.StableRoot(a);
            var destination = PathRules.StableRoot(b);
            require(source.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) &&
                destination.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase), "Fixture is missing stable volume paths");
            var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), source, destination));
            var packed = false;
            await new SyncExecutor(store).ApplyAsync(plan, new(Archive: new(1, 1)),
                new InlineProgress(p => packed |= p.Stage == "Упаковка файлов"));
            require(packed && await File.ReadAllTextAsync(Path.Combine(b, "work.xlsx")) == "saved" && Packages(b).Length == 0,
                "Volume GUID destination did not pack, copy, and clean up normally");
        });

        await check("packing requires both thresholds; small selections and disabled packing use direct copy", async () =>
        {
            foreach (var (count, size, enabled) in new[] { (15, 30 * 1024, true), (15, 600 * 1024, true), (300, 128, true), (300, 30 * 1024, false) })
            {
                var (a, b, store) = Setup();
                for (var i = 0; i < count; i++) await File.WriteAllBytesAsync(Path.Combine(a, $"f{i:D3}.docx"), new byte[size]);
                var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b));
                var progress = new InlineProgress(p => require(p.Stage != "Упаковка файлов", "Below-threshold or disabled group used packing"));
                var result = await new SyncExecutor(store).ApplyAsync(plan, new(Archive: enabled ? new() : null), progress);
                require(result.Source.SameContent(result.Destination), "Direct copy mismatch");
            }
        });

        await check("limits and free space split packages or select direct transfer", async () =>
        {
            foreach (var (max, free, expected) in new[] { (85000, 1048576, 3), (1048576, 350000, 3), (1048576, 70000, 0) })
            {
                var (a, b, store) = Setup();
                var bytes = new byte[30 * 1024];
                new Random(31).NextBytes(bytes);
                for (var i = 0; i < 5; i++) await File.WriteAllBytesAsync(Path.Combine(a, $"f{i}.xlsx"), bytes);
                var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b));
                var packages = new HashSet<string>();
                bool Observe()
                {
                    foreach (var path in Packages(b))
                    {
                        packages.Add(path);
                        require(new FileInfo(path).Length <= max, "Package exceeded file system limit");
                    }
                    return true;
                }
                var result = await new SyncExecutor(store).ApplyAsync(plan,
                    new(ContextAvailable: Observe, MaxFileBytes: max, Archive: new(1, 1, _ => free)));
                require(packages.Count == expected && result.Source.SameContent(result.Destination), $"Expected {expected} packages, found {packages.Count}");
            }
        });
        await check("cancellation during transmission of a ZIP removes the partial archive", async () =>
        {
            var (a, b, store) = Setup();
            await File.WriteAllBytesAsync(Path.Combine(a, "transfer.xlsx"), new byte[512 * 1024]);
            var request = new SyncRequest(Guid.NewGuid(), a, b);
            var plan = await new ComparisonService().CompareAsync(request);
            using var cancel = new CancellationTokenSource();
            var progress = new InlineProgress(p => { if (p.Stage == "Передача архива" && p.Completed < p.Total) cancel.Cancel(); });
            try { await new SyncExecutor(store).ApplyAsync(plan, new(SpeedLimitMiB: 1, Archive: new(1, 1)), progress, cancel.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            require(cancel.IsCancellationRequested && Directory.GetFileSystemEntries(b).Length == 0 &&
                await store.LoadAsync(request.PairId) == null, "Interrupted archive transfer left incomplete data or a confirmed state");
        });

        await check("package checksum, disconnect recovery, cancellation and source edits preserve the old destination", async () =>
        {
            foreach (var fault in new[] { "corrupt", "disconnect", "cancel", "edit" })
            {
                var (a, b, store) = Setup();
                var source = Path.Combine(a, "f.xlsx");
                var target = Path.Combine(b, "f.xlsx");
                await File.WriteAllTextAsync(source, "last saved revision");
                await File.WriteAllTextAsync(target, "original");
                var request = new SyncRequest(Guid.NewGuid(), a, b);
                var plan = await new ComparisonService().CompareAsync(request);
                using var cancellation = new CancellationTokenSource();
                var faulted = false;
                bool Context()
                {
                    var path = Packages(b).SingleOrDefault(p => new FileInfo(p).Length > 50);
                    if (path == null || faulted) return fault != "disconnect" || !faulted;
                    faulted = true;
                    if (fault == "corrupt")
                    {
                        using var damaged = File.OpenWrite(path);
                        damaged.WriteByte(0);
                    }
                    else if (fault == "cancel") cancellation.Cancel();
                    else if (fault == "edit") File.WriteAllText(source, "new save after packaging");
                    return fault != "disconnect";
                }
                var executor = new SyncExecutor(store);
                Exception? failure = null;
                try { await executor.ApplyAsync(plan, new(ContextAvailable: Context, Archive: new(1, 1)), token: cancellation.Token); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { failure = ex; }
                require(faulted && failure != null && await File.ReadAllTextAsync(target) == "original" &&
                    await store.LoadAsync(request.PairId) == null, fault + " changed target or confirmed state");
                if (fault == "corrupt") require(failure!.Message.Contains("SHA256"), "Corruption was not detected at archive verification");
                if (fault == "cancel") require(failure is OperationCanceledException, "Transfer cancellation was not recognized");
                if (fault == "disconnect")
                {
                    require(Packages(b).Length == 1 && await executor.RecoverAsync(contextAvailable: _ => false) == 0, "Disconnected archive lost its journal");
                    require(await executor.RecoverAsync(contextAvailable: _ => true) == 1, "Reconnected archive was not recovered");
                }
                require(Packages(b).Length == 0, fault + " left a temporary file");
                var retry = await new ComparisonService().CompareAsync(request);
                await executor.ApplyAsync(retry, new(Archive: new(1, 1)));
                require(await File.ReadAllTextAsync(target) == await File.ReadAllTextAsync(source), fault + " could not be retried");
            }
        });
    }

    private sealed class InlineProgress(Action<SyncProgress> report) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => report(value);
    }
}
