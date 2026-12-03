using System.Diagnostics;
using System.Text.Json;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;

if (!OperatingSystem.IsWindows() || args is not [var output]) throw new ArgumentException("Use Windows and supply the report path.");
var fixture = Directory.CreateTempSubdirectory("sithi-boundary-cost-");
try
{
    var pairs = Enumerable.Range(1, 32).Select(i => new FolderPair
    {
        Name = $"Temporary pair {i}",
        Source = fixture.CreateSubdirectory($"source-{i}").FullName,
        Destination = fixture.CreateSubdirectory($"target-{i}").FullName
    }).ToArray();
    PairBoundaries.Validate(pairs[0], pairs[..4]);
    var measurements = new List<Sample>();
    foreach (var count in new[] { 1, 8, 16, 32 })
    {
        var profiles = pairs[..count];
        for (var run = 1; run <= 5; run++)
        {
            var start = Stopwatch.GetTimestamp();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            PairBoundaries.Validate(profiles[0], profiles);
            measurements.Add(new(count, run, GC.GetAllocatedBytesForCurrentThread() - allocated,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds));
        }
    }

    var alias = pairs[1] with { Destination = PathRules.StableRoot(pairs[0].Destination) };
    var rejected = false;
    try { PairBoundaries.Validate(pairs[0], [pairs[0], alias]); }
    catch (IOException ex) when (ex.Message.Contains("Пара пересекается")) { rejected = true; }
    if (!rejected) throw new InvalidOperationException("The overlapping Windows volume alias was accepted.");
    var nested = fixture;
    for (var i = 0; i < 8; i++) nested = nested.CreateSubdirectory(new string('d', 68) + i);
    if (nested.FullName.Length <= 500 || !PathRules.Contains(fixture.FullName, PathRules.StableRoot(nested.FullName)))
        throw new InvalidOperationException("The long Windows volume-alias path was not recognized.");

    var report = JsonSerializer.Serialize(new
    {
        Windows = Environment.OSVersion.VersionString,
        AliasOverlapBlocked = rejected,
        LongPathLength = nested.FullName.Length,
        Samples = measurements
    }, new JsonSerializerOptions { WriteIndented = true });
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
    File.WriteAllText(output, report);
    Console.WriteLine(report);
}
finally { fixture.Delete(recursive: true); }

internal sealed record Sample(int Profiles, int Run, long AllocatedBytes, double Milliseconds);
