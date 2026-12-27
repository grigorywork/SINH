using Sinh.Core;

internal static class TwoWayChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> check, Action<bool, string> require, string temp)
    {
        (string A, string B, StateStore Store, SyncRequest Request) Setup(bool deletes = false)
        {
            var root = Path.Combine(temp, Guid.NewGuid().ToString("N")); var a = Path.Combine(root, "A"); var b = Path.Combine(root, "B"); Directory.CreateDirectory(a); Directory.CreateDirectory(b); return (a, b, new(Path.Combine(root, "data")), new(Guid.NewGuid(), a, b, SyncMode.TwoWay, deletes));
        }
        async Task<ConfirmedState> Apply(SyncRequest r, StateStore store, ConfirmedState? state = null) => await new SyncExecutor(store).ApplyAsync(await new ComparisonService().CompareAsync(r, state));
        await check("two-way conflicts reserve names found only in the baseline or later in the scan", () =>
        {
            var (a, b, _, request) = Setup();
            static Entry FileEntry(string name, char hash) => new(name, false, 1, new string(hash, 64), DateTime.UnixEpoch);
            var left = TreeSnapshot.Create(a, [FileEntry("note.txt", 'A')]);
            var right = TreeSnapshot.Create(b, [FileEntry("note.txt", 'B'), FileEntry("Note (USB-BBBBBBBB-2).txt", 'C')]);
            var prior = new ConfirmedState(SyncPlanner.Fingerprint(request),
                TreeSnapshot.Create(a, [FileEntry("note (USB-BBBBBBBB).txt", 'D')]), TreeSnapshot.Create(b, []), DateTimeOffset.UnixEpoch);
            var plan = new SyncPlanner().Build(request, left, right, prior);
            var alternate = plan.Operations.Where(o => o.RelativePath == "note (USB-BBBBBBBB-3).txt").ToArray();
            require(alternate.Length == 2 && alternate.All(o => o.SourceRoot == b && o.SourceRelativePath == "note.txt"),
                "Conflict path collided with a reserved name or referred to the wrong source");
            return Task.CompletedTask;
        });
        await check("two-way conflict redirects descendants only and keeps canonical parent spelling", () =>
        {
            var (a, b, _, request) = Setup();
            static Entry Folder(string name) => new(name, true, 0, "", DateTime.UnixEpoch);
            static Entry Doc(string name) => new(name, false, 1, "content", DateTime.UnixEpoch);
            var child = Path.Combine("item", "sub", "file");
            var neighbor = Path.Combine("ITEM2", "report");
            var source = TreeSnapshot.Create(a, [Doc("item"), Folder("Item2")]);
            var target = TreeSnapshot.Create(b, [Folder("item"), Folder(Path.Combine("item", "sub")), Doc(child), Folder("ITEM2"), Doc(neighbor)]);
            var plan = new SyncPlanner().Build(request, source, target);
            require(plan.Operations.Any(o => o.Root == a && o.SourceRelativePath == child &&
                o.RelativePath == Path.Combine("item (USB-folder)", "sub", "file")), "Subtree lost during file/directory conflict");
            require(plan.Operations.Any(o => o.Root == a && o.SourceRelativePath == neighbor &&
                o.RelativePath == Path.Combine("Item2", "report")), "Neighbor redirected or parent spelling lost");
            return Task.CompletedTask;
        });
        await check("two-way first union and repeat", async () =>
        {
            var (a, b, store, r) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "pc"), "a"); await File.WriteAllTextAsync(Path.Combine(b, "usb"), "b"); var state = await Apply(r, store);
            require(File.Exists(Path.Combine(a, "usb")) && File.Exists(Path.Combine(b, "pc")), "Union failed"); require((await new ComparisonService().CompareAsync(r, state)).Operations.Count == 0, "Two-way repeat not idempotent");
        });
        await check("two-way simultaneous changes preserve both versions", async () =>
        {
            var (a, b, store, r) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "note.txt"), "initial"); var state = await Apply(r, store); await File.WriteAllTextAsync(Path.Combine(a, "note.txt"), "pc edit"); await File.WriteAllTextAsync(Path.Combine(b, "note.txt"), "usb edit");
            var plan = await new ComparisonService().CompareAsync(r, state); require(plan.Conflicts.Count == 1, "Missing conflict"); var after = await new SyncExecutor(store).ApplyAsync(plan);
            var files = Directory.GetFiles(a); require(files.Length == 2, "Lost conflict version"); require((await Task.WhenAll(files.Select(p => File.ReadAllTextAsync(p)))).ToHashSet().SetEquals(["pc edit", "usb edit"]), "Conflict contents lost"); require(after.Source.SameContent(after.Destination), "Sides diverged");
        });
        await check("two-way deletion policy and deletion vs modification", async () =>
        {
            var (a, b, store, r) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "f"), "initial"); var state = await Apply(r, store); File.Delete(Path.Combine(a, "f")); await Apply(r, store, state); require(File.Exists(Path.Combine(a, "f")), "Deletion propagated without rule");
            r = r with { AllowDeletes = true }; state = await Apply(r, store); File.Delete(Path.Combine(a, "f")); await File.WriteAllTextAsync(Path.Combine(b, "f"), "edited USB"); var plan = await new ComparisonService().CompareAsync(r, state); require(plan.Conflicts.Count == 1, "Deletion/edit conflict missing"); state = await new SyncExecutor(store).ApplyAsync(plan); require(await File.ReadAllTextAsync(Path.Combine(a, "f")) == "edited USB", "Edited version lost");
            File.Delete(Path.Combine(a, "f")); await Apply(r, store, state); require(!File.Exists(Path.Combine(b, "f")), "Explicit deletion not propagated");
        });
        await check("deleting the last file on either side preserves both roots and permits repeat sync", async () =>
        {
            foreach (var deletes in new[] { false, true }) foreach (var sourceSide in new[] { false, true })
            {
                var (a, b, store, request) = Setup(deletes);
                var ar = Path.Combine(a, "Изображения", "Wallpapers"); var br = Path.Combine(b, "Обои");
                Directory.CreateDirectory(ar); Directory.CreateDirectory(br);
                var r = request with { Source = PathRules.StableRoot(ar), Destination = PathRules.StableRoot(br) };
                await File.WriteAllTextAsync(Path.Combine(ar, "Последний English 🌊.txt"), "one file");
                var state = await Apply(r, store);
                File.Delete(Path.Combine(sourceSide ? ar : br, "Последний English 🌊.txt"));
                state = await Apply(r, store, state);
                require(Directory.Exists(ar) && Directory.Exists(br), "Deleting a file removed a configured root");
                require(Directory.GetFiles(ar).Length == (deletes ? 0 : 1) && Directory.GetFiles(br).Length == (deletes ? 0 : 1), "Deletion policy changed");
                require((await new ComparisonService().CompareAsync(r, state)).Operations.Count == 0, "Repeat after last-file deletion failed");
            }
        });
        await check("two-way file/directory conflict preserves whole subtree", async () =>
        {
            var (a, b, store, r) = Setup(); await File.WriteAllTextAsync(Path.Combine(a, "item"), "pc file"); Directory.CreateDirectory(Path.Combine(b, "item")); await File.WriteAllTextAsync(Path.Combine(b, "item", "child"), "usb child"); var state = await Apply(r, store);
            require(await File.ReadAllTextAsync(Path.Combine(a, "item")) == "pc file", "File lost"); require(Directory.GetFiles(a, "child", SearchOption.AllDirectories).Length == 1, "Subtree lost"); require(state.Source.SameContent(state.Destination), "Mixed-type conflict diverged");
        });
    }
}
