using System.Diagnostics;
using System.Text.Json;
using Sinh.App;
using Sinh.Settings;

var fixture = Directory.CreateTempSubdirectory("sithi-backup-audit-");
App.DataDirectory = fixture.FullName;
try
{
    using var store = new SettingsStore(Path.Combine(fixture.FullName, "settings.json"));
    var before = Timer.ActiveCount;
    using (var backups = new ConfigurationBackups(store))
    {
        WaitUntil(() => Timer.ActiveCount == before + 1, TimeSpan.FromSeconds(5),
            "The isolated service did not register its timer.");
        if (store.Current.ConfigurationBackupDays != 0 || Directory.Exists(ConfigurationBackups.DirectoryPath))
            throw new InvalidOperationException("The audit did not start with automatic backups disabled.");
        Console.WriteLine($"With automatic backups disabled, active timers: {before} before startup, {Timer.ActiveCount} after startup.");

        var clock = Stopwatch.StartNew();
        await store.UpdateAsync(s => s with { ConfigurationBackupDays = 1 });
        WaitUntil(() => Directory.Exists(ConfigurationBackups.DirectoryPath) &&
            Directory.EnumerateFiles(ConfigurationBackups.DirectoryPath, "settings-*.json").Any(),
            TimeSpan.FromSeconds(75), "Enabling automatic backups did not write the first export.");
        var saved = Directory.GetFiles(ConfigurationBackups.DirectoryPath, "settings-*.json").Single();
        using var export = JsonDocument.Parse(File.ReadAllText(saved));
        if (export.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The first backup did not contain settings.");
        Console.WriteLine($"Enabling daily backups wrote one JSON export after {clock.Elapsed.TotalSeconds:F2} elapsed seconds.");
    }

    WaitUntil(() => Timer.ActiveCount == before, TimeSpan.FromSeconds(5),
        "Disposing the worker left a timer active.");
    Console.WriteLine("The service released its timer on exit.");
}
finally
{
    fixture.Delete(recursive: true);
}

static void WaitUntil(Func<bool> condition, TimeSpan timeout, string error)
{
    var clock = Stopwatch.StartNew();
    while (!condition())
    {
        if (clock.Elapsed >= timeout) throw new InvalidOperationException(error);
        Thread.Sleep(20);
    }
}
