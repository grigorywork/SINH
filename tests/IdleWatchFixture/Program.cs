using Sinh.Core;
using Sinh.Settings;

if (args is not [var fixture, var settingsPath])
    throw new ArgumentException("Supply the fixture folder and settings destination.");

var pairs = new List<FolderPair>();
for (var i = 1; i <= 16; i++)
{
    var source = Directory.CreateDirectory(Path.Combine(fixture, $"source-{i}")).FullName;
    var destination = Directory.CreateDirectory(Path.Combine(fixture, $"target-{i}")).FullName;
    var text = $"SITHI idle watcher fixture {i}";
    File.WriteAllText(Path.Combine(source, "saved.txt"), text);
    File.WriteAllText(Path.Combine(destination, "saved.txt"), text);
    var request = new SyncRequest(Guid.NewGuid(), PathRules.StableRoot(source), PathRules.StableRoot(destination));
    pairs.Add(new()
    {
        Id = request.PairId,
        Name = $"Watched {i:D2}",
        Source = source,
        Destination = destination,
        WatchChanges = true,
        ApprovedRoots = SyncPlanner.Fingerprint(request)
    });
}

using var store = new SettingsStore(settingsPath);
await store.UpdateAsync(s => s with { Pairs = pairs, ScanMinutes = 1440, GroupPairs = false, NotifySuccess = false });
