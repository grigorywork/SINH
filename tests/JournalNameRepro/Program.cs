using System.Text.Json;
using Sinh.Core;

var fixture = Directory.CreateTempSubdirectory("sithi-journal-name-");
try
{
    var source = fixture.CreateSubdirectory("source").FullName;
    var target = fixture.CreateSubdirectory("target").FullName;
    var data = fixture.CreateSubdirectory("data").FullName;
    var journal = Directory.CreateDirectory(Path.Combine(data, "journal", "active")).FullName;
    var ordinary = Path.Combine(target, ".sinh-report.tmp");
    var internalFile = Path.Combine(target, ".sinh-" + Guid.NewGuid().ToString("N") + ".tmp");
    await File.WriteAllTextAsync(ordinary, "ordinary temporary file");
    await File.WriteAllTextAsync(internalFile, "incomplete application transfer");
    await File.WriteAllTextAsync(Path.Combine(journal, "invalid-path.json"),
        JsonSerializer.Serialize(new JournalState(Guid.NewGuid(), source, target, "Применение", 0, 1, ordinary)));
    var valid = Path.Combine(journal, Guid.NewGuid().ToString("N") + ".json");
    await File.WriteAllTextAsync(valid, JsonSerializer.Serialize(
        new JournalState(Guid.NewGuid(), source, target, "Применение", 0, 1, internalFile)));
    var executor = new SyncExecutor(new(data));
    await executor.RecoverAsync();
    Console.WriteLine($"Application temp removed: {!File.Exists(internalFile)}");
    Console.WriteLine($"Ordinary file preserved: {File.Exists(ordinary)}");
    Console.WriteLine($"Recovery warnings: {executor.RecoveryWarnings.Count}");
    if (args is ["--expect-bad-cleanup"])
    {
        if (File.Exists(ordinary) || File.Exists(internalFile) || executor.RecoveryWarnings.Count != 0)
            throw new InvalidOperationException("The mistaken cleanup did not reproduce.");
        Console.WriteLine("REPRO: ordinary temporary file was deleted during journal recovery.");
        return;
    }
    if (!File.Exists(ordinary)) throw new InvalidOperationException("REPRO: recovery deleted a normal file after accepting an invalid temporary name from the journal.");
    if (File.Exists(internalFile) || executor.RecoveryWarnings.Count != 1)
        throw new InvalidOperationException("Expected cleanup of the application temp and one warning for the invalid entry.");
    Console.WriteLine("PASS: preserved the ordinary file while still cleaning up a legitimate transfer temp.");
}
finally { fixture.Delete(recursive: true); }
