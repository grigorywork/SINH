using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sinh.App;
using Sinh.Settings;

// This probe is compiled into the Windows test executable only. Both real app projects stay unchanged.
internal static class MeasureViews
{
    internal static async Task<int> RunAsync(Sinh.App.App app)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var root = Directory.CreateTempSubdirectory("sithi-eight-views-").FullName;
        var name = Environment.GetEnvironmentVariable("CASE")!;
        var limit = int.Parse(Environment.GetEnvironmentVariable("VIEW_SECONDS")!);
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("OUT_FILE")!);
        try
        {
            using var store = new SettingsStore(Path.Combine(root, "settings.json"));
            using var localization = new LocalizationService(store);
            using var appearance = new AppearanceService(store);
            var pairs = Enumerable.Range(0, 256).Select(i => new FolderPair
            {
                Id = new Guid(i + 1, 0, 0, new byte[8]), Name = "Сметы " + i,
                Source = Path.Combine(root, "ПТО", i.ToString()), Destination = Path.Combine(root, "USB", i.ToString())
            }).ToArray();
            await store.UpdateAsync(s => s with { Pairs = pairs, GroupPairs = false });
            var vm = new MainViewModel(store);
            var window = new MainWindow(vm);
            app.MainWindow = window;
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            // Replay confirmed timestamps only. Excludes file IO and fixture serialization from the UI comparison.
            var load = typeof(MainViewModel).GetMethod("Load", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Action<AppSettings>>(vm);
            var resets = 0;
            vm.List.View.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
            var sequence = 0;
            using var process = Process.GetCurrentProcess();
            var total = Stopwatch.StartNew();
            var batch = 0;
            var state = store.Current;
            do
            {
                var grouped = batch % 2 == 0;
                var snapshots = new List<AppSettings>();
                state = state with { GroupPairs = grouped };
                load(state);
                if (grouped) vm.Pairs[0].FolderGroup.Expanded = true;
                for (int i = 0; i < 40; i++)
                {
                    var next = state.Pairs.ToArray();
                    var row = sequence++ % next.Length;
                    next[row] = next[row] with { LastSuccess = DateTimeOffset.UnixEpoch.AddSeconds(sequence) };
                    snapshots.Add(state = state with { Pairs = next });
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var start = DateTimeOffset.UtcNow;
                resets = 0;
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var clock = Stopwatch.StartNew();
                foreach (var snapshot in snapshots)
                {
                    load(snapshot);
                    window.UpdateLayout();
                }
                clock.Stop();
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                if (vm.Pairs.Count != pairs.Length || vm.Pairs.Where((r, i) => r.Pair.LastSuccess != state.Pairs[i].LastSuccess).Any())
                    throw new InvalidOperationException("Stale receipt");
                if (name == "after" && resets != 0) throw new InvalidOperationException("Unexpected list reset on timestamp");
                var recordedResets = resets;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                process.Refresh();
                var line = JsonSerializer.Serialize(new
                {
                    name, batch, grouped, start, utc = DateTimeOffset.UtcNow, seconds = total.Elapsed.TotalSeconds,
                    count = snapshots.Count, recordedResets, bytes, ms = clock.Elapsed.TotalMilliseconds,
                    process.WorkingSet64, process.PrivateMemorySize64, process.HandleCount, cpu = process.TotalProcessorTime.TotalSeconds
                });
                File.AppendAllText(output, line + Environment.NewLine);
                if (batch == 1 || batch % 100 == 0) Console.WriteLine(line);
                batch++;
                // Leave the dispatcher time to render and collect counters, including when replay is very fast.
                await Task.Delay(150);
            }
            while (total.Elapsed.TotalSeconds < limit || batch < 4);
            window.Close();
            Console.WriteLine($"PASS {name} batches={batch} seconds={total.Elapsed.TotalSeconds}");
            return 0;
        }
        finally { Directory.Delete(root, true); }
    }
}
