using System.Diagnostics;
using System.Security.Cryptography;
using Sinh.Core;

internal static class SmbInterruptionChecks
{
    private sealed class InlineProgress(Action<SyncProgress> report) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => report(value);
    }

    internal static async Task<int> RunAsync(string fixture, string destination)
    {
        if (!OperatingSystem.IsWindows() || !destination.StartsWith(@"\\localhost\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use the isolated Windows SMB fixture.");

        var local = Directory.CreateDirectory(Path.Combine(fixture, "source")).FullName;
        var physical = Path.Combine(fixture, "share", "copy");
        var stateStore = new StateStore(Path.Combine(fixture, "state"));
        var executor = new SyncExecutor(stateStore);
        var comparer = new ComparisonService();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = timeout.Token;

        var source = PathRules.StableRoot(local);
        var target = PathRules.StableRoot(destination);
        Console.WriteLine($"SMB root accessible: {target}");
        var deletion = new SyncRequest(Guid.NewGuid(), source, target, SyncMode.TwoWay, AllowDeletes: true);
        foreach (var name in new[] { "keep.txt", "delete.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(local, name), name, token);
            await File.WriteAllTextAsync(Path.Combine(physical, name), name, token);
        }
        var initial = await comparer.CompareAsync(deletion, cancellationToken: token);
        var baseline = await executor.ApplyAsync(initial, token: token);
        File.Delete(Path.Combine(local, "delete.txt"));
        var deletePlan = await comparer.CompareAsync(deletion, baseline, cancellationToken: token);
        Require(deletePlan.Operations.Count == 1 && deletePlan.Operations[0].Kind == OperationKind.DeleteFile,
            "Deleting one file on the local side produced an unexpected SMB plan.");
        await executor.ApplyAsync(deletePlan, token: token);
        Require(!File.Exists(Path.Combine(physical, "delete.txt")) &&
            await File.ReadAllTextAsync(Path.Combine(physical, "keep.txt"), token) == "keep.txt",
            "The two-way delete did not preserve the remaining file and share.");
        Console.WriteLine("PASS a single two-way delete on real SMB preserved both roots and the other file");

        var payload = new byte[4 * 1024 * 1024];
        new Random(392011).NextBytes(payload);
        var contentHash = Convert.ToHexString(SHA256.HashData(payload));
        var localFile = Path.Combine(local, "transfer.bin");
        var physicalFile = Path.Combine(physical, "transfer.bin");
        await File.WriteAllBytesAsync(localFile, payload, token);
        await File.WriteAllTextAsync(physicalFile, "original destination", token);
        var request = new SyncRequest(Guid.NewGuid(), source, target);
        var plan = await comparer.CompareAsync(request, cancellationToken: token);
        var cutRequested = false;
        var progress = new InlineProgress(value =>
        {
            if (cutRequested || value.Stage != "Копирование" || value.Completed <= 0 || value.Completed >= value.Total) return;
            cutRequested = true;
            File.WriteAllText(Path.Combine(fixture, "ready-to-disconnect"), value.Completed.ToString());
            WaitFor(fixture, "disconnected", token);
        });

        var rejected = false;
        try
        {
            await executor.ApplyAsync(plan, new(SpeedLimitMiB: 1), progress, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            rejected = true;
            Console.WriteLine($"SMB interruption exception: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
        }
        Require(cutRequested && rejected, "The SMB share did not disconnect before the pending write was committed.");
        Require(await File.ReadAllTextAsync(physicalFile, token) == "original destination",
            "The SMB interruption changed the original destination.");
        Require(await stateStore.LoadAsync(request.PairId, token) == null,
            "An incomplete SMB transfer advanced the baseline.");
        File.WriteAllText(Path.Combine(fixture, "failure-observed"), "");
        WaitFor(fixture, "reconnected", token);

        Require(await executor.RecoverAsync(token) == 1, "The interrupted transfer journal was not recovered.");
        Require(!Directory.EnumerateFiles(physical, ".sinh-*.tmp").Any(),
            "Recovery left an owned temporary transfer in the reconnected share.");
        var refreshed = await comparer.CompareAsync(request, cancellationToken: token);
        await executor.ApplyAsync(refreshed, token: token);
        var actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(physicalFile, token)));
        Require(actual == contentHash, "The repeated SMB copy failed SHA256 verification.");
        Require(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(localFile, token))) == contentHash,
            "The interrupted or repeated transfer changed the original source.");
        Console.WriteLine("PASS SMB interruption during a real write preserved the original and baseline; recovery and repeat passed SHA256");
        return 0;
    }

    private static void WaitFor(string fixture, string marker, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(fixture, marker)))
        {
            token.ThrowIfCancellationRequested();
            if (watch.Elapsed > TimeSpan.FromSeconds(45)) throw new TimeoutException($"Missing fixture signal: {marker}");
            Thread.Sleep(30);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
