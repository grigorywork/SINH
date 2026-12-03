using System.IO;
using System.Text.Json;
using Sinh.App;
using Sinh.Core;
using Sinh.Settings;

internal static class FailureChecks
{
    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    internal static async Task RunAsync(MainViewModel model, string directory)
    {
        var source = Path.Combine(directory, "Диагностика", "Wallpapers"); var target = Path.Combine(directory, "Обои");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        var pair = new FolderPair { Source = source, Destination = target, Mode = Sinh.Settings.SyncMode.TwoWay };
        // Simulate the original lookup failing while a subsequent metadata probe sees the folder again.
        var error = new RootAccessException(source, RootFailure.Missing, new DirectoryNotFoundException("Root lookup failed"));
        var report = await SyncFailureReport.CaptureAsync(Path.Combine(directory, "diagnostics"), pair, pair, "Сравнение", error, 30);
        using (var parsed = JsonDocument.Parse(report))
        {
            Require(parsed.RootElement.GetProperty("Error").GetString()!.Contains("Root lookup failed"), "Native error/stack chain lost");
            Require(parsed.RootElement.GetProperty("Roots")[0].GetProperty("Attributes").GetString()!.Contains("Directory"), "Post-failure root metadata not captured");
        }
        Require(Directory.GetFiles(Path.Combine(directory, "diagnostics", "errors"), "*.json").Length == 1, "Local error report missing");
        var blocked = Path.Combine(directory, "blocked-log"); await File.WriteAllTextAsync(blocked, "not a directory");
        var fallback = await SyncFailureReport.CaptureAsync(blocked, pair, pair, "Сравнение", error, 30);
        Require(fallback.Contains("Root lookup failed") && fallback.Contains("Diagnostic log:"), "Log failure hid the original error");
        model.SetError(error, report); Require(model.HasError && model.CopyError.CanExecute(null), "Error-copy action missing");
        model.CopyError.Execute(null); Require(System.Windows.Clipboard.GetText() == report, "Error-copy action lost diagnostic data");
        model.SetStatus("Готово"); Require(!model.HasError && !model.CopyError.CanExecute(null) && model.ErrorDetails == null, "Success retained stale diagnostic state");
        Console.WriteLine("PASS precise root failure metadata, local report/fallback and copy-error lifecycle");

        // Match the reported topology: a successful independent copy, followed by one deletion in a pair on the same volume.
        var downloads = Directory.CreateDirectory(Path.Combine(directory, "independent-downloads")).FullName;
        var copy = Directory.CreateDirectory(Path.Combine(directory, "Загрузки")).FullName;
        await File.WriteAllTextAsync(Path.Combine(downloads, "report.txt"), "independent");
        var independent = new FolderPair { Source = downloads, Destination = copy };
        var a = WindowsVolumes.BindLocal(source) ?? throw new Exception("No Windows volume identity for the source");
        var b = WindowsVolumes.BindLocal(target) ?? throw new Exception("No Windows volume identity for the destination");
        Require(a.Id == b.Id, "Both sides must be on the same mounted volume");
        pair = pair with { SourceVolumeId = a.Id, SourceRelativePath = a.Relative, UsbId = b.Id, UsbRelativePath = b.Relative, AllowDeletes = true };
        foreach (var file in new[] { "удалить.txt", "оставить.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(source, file), file);
            await File.WriteAllTextAsync(Path.Combine(target, file), file);
        }

        using var settings = new SettingsStore(Path.Combine(directory, "root-repro-settings.json"));
        await settings.UpdateAsync(s => s with { Pairs = [independent, pair] });
        using var reproModel = new MainViewModel(settings);
        var stateStore = new StateStore(Path.Combine(directory, "root-repro-state"));
        using var coordinator = new SyncCoordinator(reproModel, stateStore);
        var copyRow = reproModel.Pairs.Single(p => p.Pair.Id == independent.Id);
        var twoWayRow = reproModel.Pairs.Single(p => p.Pair.Id == pair.Id);
        Require(await reproModel.RunPair!(copyRow, true), "Independent copy failed");
        Require(await reproModel.RunPair(twoWayRow, true), "Two-way baseline failed");
        File.Delete(Path.Combine(source, "удалить.txt"));
        Require(await reproModel.RunPair(twoWayRow, true) && !reproModel.HasError, "One delete reported a folder problem in the two-way pair");
        Require(Directory.Exists(source) && Directory.Exists(target) && !File.Exists(Path.Combine(target, "удалить.txt")) &&
            await File.ReadAllTextAsync(Path.Combine(target, "оставить.txt")) == "оставить.txt" &&
            await File.ReadAllTextAsync(Path.Combine(copy, "report.txt")) == "independent",
            "Two-way deletion changed a root or an unrelated file");
        Require(await reproModel.RunPair(twoWayRow, true), "Repeating after one deletion failed");
        Console.WriteLine("PASS WPF coordinator single-file deletion and repeat on the same real volume after an independent copy");
    }
}
