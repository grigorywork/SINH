using Sinh.App;
using Sinh.Settings;
using System.IO;
using System.Windows;

internal static class ProgressProbe
{
    internal static async Task<int> MeasureAsync(Sinh.App.App app)
    {
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var path = Directory.CreateTempSubdirectory("sithi-events-").FullName;
        try
        {
            using var store = new SettingsStore(Path.Combine(path, "settings.json"));
            using var vm = new MainViewModel(store);
            var events = 0;
            var statuses = 0;
            var chars = 0;
            vm.PropertyChanged += (_, e) =>
            {
                events++;
                if (e.PropertyName == nameof(MainViewModel.Status)) { statuses++; chars += vm.Status.Length; }
                if (e.PropertyName == nameof(MainViewModel.ProgressInfo)) chars += vm.ProgressInfo.Length;
            };
            foreach (var workload in new[] { "warmup", "large-file", "many-files", "large-file", "many-files" })
            {
                var values = Enumerable.Range(1, 10000).Select(i => new Sinh.Core.SyncProgress(
                    "Копирование", workload == "many-files" ? $"sample-{i}.xlsx" : "test.pdf", i, 10000)).ToArray();
                events = statuses = chars = 0;
                long start = GC.GetAllocatedBytesForCurrentThread();
                foreach (var value in values) vm.ReportProgress(value);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
                if (vm.ProgressValue != 100 || chars == 0) throw new InvalidOperationException();
                Console.WriteLine($"MEASURE {workload} events={events} status={statuses} bytes={allocated}");
            }
            await store.UpdateAsync(s => s with { Pairs = [new FolderPair { Source = path, Destination = Path.Combine(path, "unused") }] });
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            using var reloaded = new MainViewModel(store);
            Console.WriteLine($"FOOTER {reloaded.Pairs.Count} {reloaded.Status}");
            return 0;
        }
        finally { Directory.Delete(path, true); }
    }
}
