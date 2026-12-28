using Sinh.App;
using Sinh.Settings;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

internal static class GroupMeasure
{
    // One new process per arm, same private directories for both arms of every pair.
    // Time only Build(), including the real filesystem checks. Warm-up and output stay outside.
    internal static int Run(string root, int milliseconds)
    {
        if (milliseconds <= 0 || !Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return 2;
        App.DataDirectory = Path.Combine(root, "state");
        var target = Directory.CreateDirectory(Path.Combine(root, "copies")).FullName;
        var paths = Enumerable.Range(0,32).Select(i =>
            Directory.CreateDirectory(Path.Combine(root, $"Проект {i:00}")).FullName).ToArray();
        using var proc = Process.GetCurrentProcess();
        var assembly = typeof(FolderPairDraft).Assembly;
        var build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location)));
        var rows = new List<object>();
        foreach (var size in new[] {1,12,32})
        {
            var draft = new FolderPairDraft(new(),true,"Объекты", FolderSelection.Map(paths.Take(size),target,true),
                target,true,UsbSide.Destination,SyncMode.Updates,false,true,false,false,0,[]);
            var t = Stopwatch.GetTimestamp();
            do { draft.Build([]); } while (Stopwatch.GetElapsedTime(t).TotalMilliseconds < 300);
            var utc = DateTimeOffset.UtcNow;
            var cpu = proc.TotalProcessorTime;
            var iteration = 0;
            FolderPair[] result;
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            do
            {
                result = draft.Build([]);
                iteration++;
            } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < milliseconds);
            var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var cpuSeconds = (proc.TotalProcessorTime - cpu).TotalSeconds;
            if (result.Length != size || result.Select(p=>p.Id).Distinct().Count()!=size ||
                result.Where((p,i)=>p.Source != paths[i] || p.Destination != draft.Roots[i].Destination ||
                    p.SourceVolumeId is null || p.UsbId is null || !Directory.Exists(p.Destination)).Any())
                throw new InvalidDataException("Incorrect folder mappings");
            // Ignore only generated IDs, check the entire remaining profile, order and bindings.
            var normalized = JsonSerializer.SerializeToUtf8Bytes(result.Select(p=>p with {Id=Guid.Empty}));
            var fingerprint = Convert.ToHexString(SHA256.HashData(normalized));
            rows.Add(new { size, utc, elapsed, bytes, cpuSeconds, iteration, fingerprint });
        }
        Console.WriteLine(JsonSerializer.Serialize(new {build, hash, rows}));
        return 0;
    }
}
