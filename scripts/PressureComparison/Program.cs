using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Sinh.Core;

var root = Directory.CreateTempSubdirectory("sithi-pressure-compare-");
var results = new List<object>();
using var process = Process.GetCurrentProcess();
try
{
    var state = new StateStore(root.CreateSubdirectory("reports").FullName);
    var pair = Guid.NewGuid();
    var transfer = new TransferReport(DateTimeOffset.UtcNow, [new("last-transfer.xlsx", true, false)]);
    await state.SaveTransferAsync(pair, transfer);
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        try
        {
            await state.SaveTransferAsync(pair, transfer with { Files = [new("cancelled.xlsx", true, false)] }, cancelled.Token);
            throw new InvalidOperationException("A cancelled snapshot was published.");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
    }
    if ((await state.LoadTransferAsync(pair))?.Files.Single().RelativePath != transfer.Files[0].RelativePath ||
        Directory.EnumerateFiles(state.DirectoryPath, "*.tmp", SearchOption.AllDirectories).Any())
        throw new IOException("Cancellation did not preserve the earlier state.");
    await Measure("atomic-state-write-150", async () =>
    {
        for (var index = 0; index < 150; index++) await state.SaveTransferAsync(pair, transfer);
    });

    var many = root.CreateSubdirectory("small");
    var mixed = root.CreateSubdirectory("mixed");
    var random = new Random(53179);
    await Seed(many, 320, 4096, ".bin");
    await Seed(mixed, 320, 30 * 1024, ".xlsx");
    await Seed(mixed, 2, 2 * 1024 * 1024, ".pdf");
    await Copy("small-direct-320", many, false);
    if (args[1] == "packed-first")
    {
        await Copy("mixed-packed-322", mixed, true);
        await Copy("mixed-direct-322", mixed, false);
    }
    else
    {
        await Copy("mixed-direct-322", mixed, false);
        await Copy("mixed-packed-322", mixed, true);
    }
    await File.WriteAllTextAsync(args[0], JsonSerializer.Serialize(new
    {
        CoreSHA256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(typeof(StateStore).Assembly.Location))),
        Measurements = results
    }, new JsonSerializerOptions { WriteIndented = true }));

    async Task Seed(DirectoryInfo folder, int count, int length, string extension)
    {
        var payload = new byte[length];
        for (var index = 0; index < count; index++)
        {
            random.NextBytes(payload);
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, $"{index:D4}{extension}"), payload);
        }
    }

    async Task Copy(string name, DirectoryInfo source, bool packing)
    {
        var destination = root.CreateSubdirectory("to-" + name);
        var store = new StateStore(root.CreateSubdirectory("state-" + name).FullName);
        var request = new SyncRequest(Guid.NewGuid(), source.FullName, destination.FullName);
        var plan = await new ComparisonService().CompareAsync(request);
        await Measure(name, async () =>
        {
            var progress = new PackingProgress();
            var result = await new SyncExecutor(store).ApplyAsync(plan, new(History: false, Archive: packing ? new() : null), progress);
            if (!result.Source.SameContent(result.Destination) || packing != progress.Packed)
                throw new IOException("The benchmark did not produce verified files in the requested mode.");
        });
    }

    async Task Measure(string name, Func<Task> operation)
    {
        process.Refresh();
        var cpu = process.TotalProcessorTime;
        var time = Stopwatch.StartNew();
        await operation();
        time.Stop();
        process.Refresh();
        var elapsed = time.Elapsed.TotalMilliseconds;
        results.Add(new { Scenario = name, Milliseconds = elapsed, CpuMilliseconds = (process.TotalProcessorTime - cpu).TotalMilliseconds,
            PeakWorkingSetBytes = process.PeakWorkingSet64, WorkingSetBytes = process.WorkingSet64 });
        Console.WriteLine($"{name}: {elapsed:F1} ms");
    }
}
finally { root.Delete(recursive: true); }

file sealed class PackingProgress : IProgress<SyncProgress>
{
    public bool Packed { get; private set; }
    public void Report(SyncProgress value) => Packed |= value.Stage == "Упаковка файлов";
}
