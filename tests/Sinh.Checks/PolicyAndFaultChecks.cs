using Sinh.Core;

internal static class PolicyAndFaultChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> check, Action<bool, string> require, string temporary)
    {
        (string A, string B, string Data) Setup()
        {
            var root = Path.Combine(temporary, Guid.NewGuid().ToString("N")); var a = Path.Combine(root, "A"); var b = Path.Combine(root, "B"); Directory.CreateDirectory(a); Directory.CreateDirectory(b); return (a, b, Path.Combine(root, "data"));
        }
        await check("review policy distinguishes ordinary runs, USB direction and two-way conflicts", async () =>
        {
            var (a, b, _) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "file"), "data"); var request = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(request);
            require(!PlanReviewPolicy.RequiresReview(plan, false, null), "Manual preview enabled by default");
            require(PlanReviewPolicy.RequiresReview(plan, false, plan.Fingerprint, showManualPlan: true), "Manual preview setting ignored");
            require(PlanReviewPolicy.RequiresReview(plan, true, null), "New profile auto-applied");
            require(!PlanReviewPolicy.RequiresReview(plan, true, plan.Fingerprint), "Ordinary configured run asks again");
            require(PlanReviewPolicy.RequiresReview(plan with { DestinationChanged = true }, true, plan.Fingerprint), "USB changes auto-overwritten");
            var two = request with { Mode = SyncMode.TwoWay }; var twoPlan = plan with { Request = two, Fingerprint = SyncPlanner.Fingerprint(two), DestinationChanged = true };
            require(!PlanReviewPolicy.RequiresReview(twoPlan, true, twoPlan.Fingerprint), "Unambiguous two-way update unnecessarily blocked");
            require(PlanReviewPolicy.RequiresReview(twoPlan with { Conflicts = [new("file", "both")] }, true, twoPlan.Fingerprint), "Ambiguous conflict not reviewed");
            var reverse = request with { Source = b, Destination = a };
            require(PlanReviewPolicy.RequiresReview(plan with { Request = reverse, Fingerprint = SyncPlanner.Fingerprint(reverse) }, true, plan.Fingerprint), "Direction change bypassed concrete preview");
        });
        await check("mass deletion requires review after configured mirror", async () =>
        {
            var (a, b, _) = Setup(); for (var i = 0; i < 12; i++) await File.WriteAllTextAsync(Path.Combine(b, "old-" + i), "x"); var request = new SyncRequest(Guid.NewGuid(), a, b, SyncMode.Mirror, true); var plan = await new ComparisonService().CompareAsync(request);
            require(PlanReviewPolicy.IsMassDeletion(plan) && PlanReviewPolicy.RequiresReview(plan, true, plan.Fingerprint), "Mass deletion auto-applied");
            require(!PlanReviewPolicy.RequiresReview(plan, false, plan.Fingerprint), "Manual mirror ignored the disabled preview setting");
        });
        await check("USB direction is shown for a different destination edit, not identical trees", async () =>
        {
            var (a, b, _) = Setup();
            var from = Path.Combine(a, "file");
            var to = Path.Combine(b, "file");
            await File.WriteAllTextAsync(from, "old");
            await File.WriteAllTextAsync(to, "old");
            var request = new SyncRequest(Guid.NewGuid(), a, b, Exclusions: ["*.tmp"]);
            var compare = new ComparisonService();
            var initial = await compare.CompareAsync(request);
            var baseline = new ConfirmedState(initial.Fingerprint, initial.Source, initial.Destination, DateTimeOffset.UtcNow);
            await File.WriteAllTextAsync(from, "same update");
            await File.WriteAllTextAsync(to, "same update");
            var identical = await compare.CompareAsync(request, baseline);
            require(identical.DestinationChanged && identical.Operations.Count == 0 && !PlanReviewPolicy.RequiresDirection(identical),
                "Identical trees asked which copy to use");
            await File.WriteAllTextAsync(Path.Combine(b, "excluded.tmp"), "leave on destination");
            var excluded = await compare.CompareAsync(request, baseline);
            require(excluded.DestinationChanged && excluded.Operations.Count == 0 && !PlanReviewPolicy.RequiresDirection(excluded),
                "An excluded file showed a direction prompt for otherwise identical copies");
            await File.WriteAllTextAsync(to, "USB update");
            var different = await compare.CompareAsync(request, baseline);
            require(PlanReviewPolicy.RequiresDirection(different), "Destination edit lost its direction prompt");
        });
        await check("forged copy cannot read outside configured snapshots", async () =>
        {
            var (a, b, data) = Setup(); var outside = Path.Combine(Path.GetDirectoryName(a)!, "outside.txt"); await File.WriteAllTextAsync(outside, "outside configured roots");
            var request = new SyncRequest(Guid.NewGuid(), a, b); var plan = await new ComparisonService().CompareAsync(request); var entry = await TreeScanner.ReadFileAsync(outside, "copied.txt");
            var forged = plan with { Operations = [new(OperationKind.CopyFile, plan.Destination.Root, "copied.txt", null, entry, Path.GetDirectoryName(outside), Path.GetFileName(outside))] }; var failed = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(forged); } catch (IOException) { failed = true; }
            require(failed && !File.Exists(Path.Combine(b, "copied.txt")), "Unconfigured source was copied");
        });
        await check("drive identity change before commit preserves destination", async () =>
        {
            var (a, b, data) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "file"), "new"); await File.WriteAllTextAsync(Path.Combine(b, "file"), "old"); var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b)); var calls = 0; var failed = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(ContextAvailable: () => Interlocked.Increment(ref calls) < 3)); } catch (IOException) { failed = true; }
            require(failed && await File.ReadAllTextAsync(Path.Combine(b, "file")) == "old", "Wrong/disconnected drive was modified");
        });
        await check("a file appearing at the final create boundary is not overwritten", async () =>
        {
            var (a, b, data) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "new.txt"), "source"); var target = Path.Combine(b, "new.txt"); var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b)); var calls = 0; var rejected = false;
            try { await new SyncExecutor(new(data)).ApplyAsync(plan, new(ContextAvailable: () => { if (++calls == 3) File.WriteAllText(target, "external new file"); return true; })); } catch (IOException) { rejected = true; }
            require(rejected && await File.ReadAllTextAsync(target) == "external new file", "A concurrent newly created file was overwritten");
        });
        if (OperatingSystem.IsWindows())
        {
            await check("Windows file sharing lock aborts comparison without deletion", async () =>
            {
                var (a, b, _) = Setup(); var path = Path.Combine(a, "locked.txt"); await File.WriteAllTextAsync(path, "locked"); await File.WriteAllTextAsync(Path.Combine(b, "keep.txt"), "keep");
                using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); var refused = false;
                try { await new ComparisonService().CompareAsync(new(Guid.NewGuid(), a, b, SyncMode.Mirror, true)); } catch (IOException) { refused = true; }
                require(refused && File.Exists(Path.Combine(b, "keep.txt")), "Locked source produced an unsafe plan");
            });
            await check("Windows native volume paths preserve scope and copy independently of DOS aliases", async () =>
            {
                var (a, b, data) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "Документ English.txt"), "stable path");
                var stableA = PathRules.StableRoot(a); var stableB = PathRules.StableRoot(b);
                require(stableA.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase), "Local root was not bound to a volume GUID");
                require(PathRules.Contains(stableA, Path.Combine(a, "Документ English.txt")) && PathRules.Contains(a, stableA), "Native alias scope disagrees");
                var refused = false; try { PathRules.ValidatePair(a, stableA); } catch (IOException) { refused = true; }
                require(refused, "Aliased identical roots accepted");
                var plan = await new ComparisonService().CompareAsync(new(Guid.NewGuid(), stableA, stableB)); await new SyncExecutor(new(data)).ApplyAsync(plan);
                require(await File.ReadAllTextAsync(Path.Combine(b, "Документ English.txt")) == "stable path", "GUID-root copy failed");
            });
        }
    }
}
