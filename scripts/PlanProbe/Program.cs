using System.Diagnostics;
using System.Text.Json;
using Sinh.Core;

var output = Path.GetFullPath(args[0]);
var seconds = int.Parse(args[1]);
var cycle = int.Parse(args[2]);
if (seconds < 1) throw new ArgumentOutOfRangeException(nameof(seconds));
var root = Directory.CreateTempSubdirectory("sithi-compare-");
try
{
    var a = root.CreateSubdirectory("from").FullName;
    var b = root.CreateSubdirectory("to").FullName;
    var stamp = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
    var random = new Random(153000 + cycle);
    var stampHash = new string('A', 64);
    var editHash = new string('B', 64);
    var old = new List<Entry>();
    var files = new List<string>();
    const int count = 10000;
    for (var i = 0; i < count; i++)
    {
        var dir = "Участок-" + i / 100;
        if (i % 100 == 0) old.Add(new(dir, true, 0, "", stamp));
        var ext = i % 20 == 19 ? ".pdf" : (i % 4 == 3 ? ".docx" : ".xlsx");
        var name = Path.Combine(dir, "Документ-" + i + ext);
        old.Add(new(name, false, ext == ".pdf" ? 2097152 : 30720, stampHash, stamp));
        files.Add(name);
    }
    // The snapshots represent independent scans. Avoid artificial reference equality of paths or hashes.
    var left = TreeSnapshot.Create(a, old);
    var right = TreeSnapshot.Create(b, old.Select(e => e with
        { RelativePath = new string(e.RelativePath.AsSpan()), Hash = new string(e.Hash.AsSpan()) }));
    var edits = random.GetItems(files.ToArray(), 50).ToHashSet(StringComparer.Ordinal);
    var edited = TreeSnapshot.Create(a, old.Select(e => edits.Contains(e.RelativePath) ? e with { Hash = editHash } : e));
    var extra = TreeSnapshot.Create(b, right.Entries.Values.Append(new("extra.pdf", false, 2097152, stampHash, stamp)));
    var id = Guid.NewGuid();
    var planner = new SyncPlanner();
    var checks = new List<(string Name, Func<Task<SyncPlan>> Run, int Copies, int Deletes, bool Changed)>();
    void Add(string name, SyncMode mode, TreeSnapshot source, TreeSnapshot dest, int copies, int deletes = 0, bool changed = false)
    {
        var req = new SyncRequest(id, a, b, mode, true);
        var baseline = new ConfirmedState(SyncPlanner.Fingerprint(req), left, right, stamp);
        checks.Add((name, () => Task.FromResult(planner.Build(req, source, dest, baseline)), copies, deletes, changed));
    }
    Add("updates-identical", SyncMode.Updates, left, right, 0);
    Add("updates-sparse", SyncMode.Updates, edited, right, edits.Count);
    Add("mirror-sparse", SyncMode.Mirror, edited, extra, edits.Count, 1, true);
    Add("two-way-identical", SyncMode.TwoWay, left, right, 0);
    Add("two-way-sparse", SyncMode.TwoWay, edited, right, edits.Count);
    // Actual file reads, same-length changed contents, identical timestamps, and ignored Office files.
    var changedIndex = cycle < 0 ? 299 : cycle % 300; // Cycle -1 is the unmeasured warmup.
    var block = new byte[30720];
    for (var i = 0; i < 303; i++)
    {
        if (i == 300) block = new byte[2097152];
        random.NextBytes(block);
        var file = "Работа-" + i + (i >= 300 ? ".pdf" : i % 4 == 0 ? ".docx" : ".xlsx");
        foreach (var dir in new[] { b, a })
        {
            if (i == changedIndex && dir == a) block[0] ^= 1;
            var path = Path.Combine(dir, file);
            File.WriteAllBytes(path, block);
            File.SetLastWriteTimeUtc(path, stamp);
        }
    }
    File.WriteAllText(Path.Combine(a, "~$ignored.xlsx"), "office");
    var service = new ComparisonService();
    var direct = new SyncRequest(id, a, b);
    checks.Add(("disk-real-save", () => service.CompareAsync(direct), 1, 0, false));

    var rows = new List<object>();
    using var process = Process.GetCurrentProcess();
    foreach (var (name, run, copies, deletes, changed) in checks)
    {
        var warmup = await run();
        var expected = warmup.Operations.Select(o => new { o.Kind, o.RelativePath, o.SourceRelativePath, o.FolderBytes, o.Bytes, Source = o.Root == a }).ToArray();
        if (warmup.Deletes != deletes || expected.Count(o => o.Kind == OperationKind.CopyFile) != copies ||
            warmup.Source.Entries.Count != (name == "disk-real-save" ? 303 : old.Count) ||
            warmup.DestinationChanged != changed || warmup.Conflicts.Count != 0 ||
            (name == "disk-real-save" && !expected.Single().RelativePath.StartsWith("Работа-" + changedIndex + ".")))
            throw new InvalidOperationException("Bad warmup: " + name);
        var cpu = process.TotalProcessorTime;
        var gc0 = GC.CollectionCount(0);
        var gc2 = GC.CollectionCount(2);
        var allocated = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        var iterations = 0;
        do
        {
            var plan = await run();
            if (plan.Operations.Count != expected.Length || plan.SourceBytes != warmup.SourceBytes ||
                plan.DestinationBytes != warmup.DestinationBytes || plan.DestinationChanged != changed || plan.Conflicts.Count != 0)
                throw new InvalidOperationException("Plan mismatch: " + name);
            for (var i = 0; i < expected.Length; i++)
            {
                var op = plan.Operations[i];
                var e = expected[i];
                if (e.RelativePath != op.RelativePath || e.Kind != op.Kind || e.Bytes != op.Bytes || e.Source != (op.Root == a))
                    throw new InvalidOperationException("Unexpected operation: " + name);
            }
            iterations++;
        } while (clock.Elapsed.TotalSeconds < seconds);
        clock.Stop();
        var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
        var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        process.Refresh();
        var row = new { name, iterations, seconds = clock.Elapsed.TotalSeconds, cpuMs, bytes,
            gen0 = GC.CollectionCount(0) - gc0, gen2 = GC.CollectionCount(2) - gc2, workingSet = process.WorkingSet64,
            warmup.SourceBytes, warmup.DestinationBytes, warmup.DestinationChanged, expected };
        rows.Add(row);
        Console.WriteLine($"{name} n={iterations} time={clock.Elapsed.TotalMilliseconds/iterations:F3}ms CPU={cpuMs/iterations:F3}ms B/op={bytes/iterations}");
    }
    File.WriteAllText(output, JsonSerializer.Serialize(new { cycle, rows }));
}
finally { root.Delete(true); }
