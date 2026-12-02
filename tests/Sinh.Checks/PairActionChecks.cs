using Sinh.Core;

internal static class PairActionChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> check, Action<bool, string> require, string temp)
    {
        (string A, string B, StateStore Store) Setup()
        {
            var root = Path.Combine(temp, Guid.NewGuid().ToString("N"));
            return (Directory.CreateDirectory(Path.Combine(root, "A")).FullName,
                Directory.CreateDirectory(Path.Combine(root, "B")).FullName, new(Path.Combine(root, "data")));
        }

        await check("file type scope protects both mirror roots, counts space and reports only applied files", async () =>
        {
            var (a, b, store) = Setup();
            await File.WriteAllTextAsync(Path.Combine(a, "new.PDF"), "PDF");
            await File.WriteAllTextAsync(Path.Combine(a, "update.pdf"), "updated!");
            await File.WriteAllTextAsync(Path.Combine(a, "source.txt"), "do not copy");
            await File.WriteAllTextAsync(Path.Combine(b, "update.pdf"), "old");
            await File.WriteAllTextAsync(Path.Combine(b, "obsolete.pdf"), "delete");
            var untouched = Directory.CreateDirectory(Path.Combine(b, "keep")).FullName;
            await File.WriteAllTextAsync(Path.Combine(untouched, "keep.txt"), "unrelated");
            var request = new SyncRequest(Guid.NewGuid(), a, b, SyncMode.Mirror, true, IncludedExtensions: ["*.PDF"]);
            var comparison = new ComparisonService();
            var plan = await comparison.CompareAsync(request);
            require(plan.Operations.Count == 3 && plan.SkippedPaths.Contains(Path.Combine("keep", "keep.txt")),
                "Out-of-scope files or their directories entered the plan");
            var estimate = StorageSpace.ForPlan(plan, _ => 5).Single();
            require(estimate.Available == 5 && estimate.FinalChange == 2 && estimate.PeakBytes == 5 && estimate.Fits == true,
                "Space estimate did not account for deletion and atomic replacement");
            require(StorageSpace.ForPlan(plan, _ => 4).Single().Fits == false, "The estimate missed insufficient space");
            require(StorageSpace.ForPlan(plan with { Operations = [] }, _ => 5).Single().Remaining == 5,
                "Checking an up-to-date pair omitted free space");

            var state = await new SyncExecutor(store).ApplyAsync(plan);
            require(!File.Exists(Path.Combine(b, "source.txt")) && !File.Exists(Path.Combine(b, "obsolete.pdf")) &&
                await File.ReadAllTextAsync(Path.Combine(untouched, "keep.txt")) == "unrelated", "Mirror modified an excluded file");
            require((await comparison.CompareAsync(request, state)).Operations.Count == 0, "Scoped mirror did not converge");
            var report = TransferReport.FromPlan(plan, state.ConfirmedAt);
            await store.SaveTransferAsync(request.PairId, report);
            var expected = new[] { new TransferredFile("new.PDF", false, false), new TransferredFile("update.pdf", true, false) };
            var saved = await new StateStore(store.DirectoryPath).LoadTransferAsync(request.PairId);
            require(saved?.Files.OrderBy(e => e.RelativePath).SequenceEqual(expected) == true, "Transfer list includes deletions or lost copied files");
            await store.SaveTransferAsync(request.PairId, TransferReport.FromPlan(plan with { Operations = [] }, DateTimeOffset.UtcNow));
            require((await store.LoadTransferAsync(request.PairId))?.CompletedAt == state.ConfirmedAt, "An empty run replaced the last transfer list");

            var history = new HistoryStore(store.DirectoryPath);
            require(state.RunId != null, "Mirror did not allocate a run ID");
            await store.SaveMirrorAsync(request.PairId, new(state.RunId!.Value, state.ConfirmedAt));
            var marker = await store.LoadMirrorAsync(request.PairId);
            var versions = await history.ListAsync(request.PairId, runId: marker!.RunId);
            require(versions.Count == 2 && (await history.ListAsync(request.PairId, runId: Guid.NewGuid())).Count == 0, "Mirror history is not scoped to the run");
            var obsolete = versions.Single(x => x.Version.RelativePath == "obsolete.pdf");
            await history.RestoreAsync(obsolete, [b], 1L << 30);
            require(await File.ReadAllTextAsync(Path.Combine(b, "obsolete.pdf")) == "delete", "Mirror version did not restore");
        });

        await check("an excluded file protects a directory of the same name on the other side", async () =>
        {
            var (a, b, store) = Setup();
            var contested = Directory.CreateDirectory(Path.Combine(a, "reports.txt")).FullName;
            await File.WriteAllTextAsync(Path.Combine(contested, "inside.pdf"), "draft");
            var target = Path.Combine(b, "reports.txt");
            await File.WriteAllTextAsync(target, "untouched");
            var request = new SyncRequest(Guid.NewGuid(), a, b, SyncMode.Mirror, true, IncludedExtensions: ["pdf"]);
            var plan = await new ComparisonService().CompareAsync(request);
            require(plan.Operations.Count == 0, "Plan would overwrite an excluded file with a directory");
            await new SyncExecutor(store).ApplyAsync(plan);
            require(await File.ReadAllTextAsync(target) == "untouched", "Mirror touched the excluded file");
        });

        await check("file type settings persist per pair without changing unrestricted fingerprints", async () =>
        {
            var (a, b, _) = Setup();
            var request = new SyncRequest(Guid.NewGuid(), a, b);
            require(SyncPlanner.Fingerprint(request) == SyncPlanner.Fingerprint(request with { IncludedExtensions = [] }) &&
                SyncPlanner.Fingerprint(request with { IncludedExtensions = ["PDF", ".docx"] }) ==
                SyncPlanner.Fingerprint(request with { IncludedExtensions = [".docx", "*.pdf"] }), "Fingerprint changed for an equivalent scope");
            require(SyncPlanner.Fingerprint(request) != SyncPlanner.Fingerprint(request with { IncludedExtensions = [".pdf"] }), "Filtered plan reused approval");
            var path = Path.Combine(temp, "types.json");
            using (var settings = new Sinh.Settings.SettingsStore(path))
                await settings.UpdateAsync(s => s with { Pairs = [new() { Source = a, Destination = b, IncludedExtensions = [".pdf"] }, new() { Source = b, Destination = a }] });
            using var loaded = new Sinh.Settings.SettingsStore(path);
            await loaded.LoadAsync();
            require(loaded.Current.Pairs[0].IncludedExtensions.SequenceEqual([".pdf"]) && loaded.Current.Pairs[1].IncludedExtensions.Count == 0,
                "File types leaked into another profile or were not saved");
        });
    }
}
