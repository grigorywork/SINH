using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Sinh.App;
using Sinh.Settings;

internal static class ListScaleAudit
{
    internal static async Task RunAsync(SettingsStore store, MainViewModel model, Window window, string fixture)
    {
        const int profileCount = 1200;
        var original = store.Current;
        var profiles = Enumerable.Range(0, profileCount).Select(index => new FolderPair
        {
            Name = "Пара " + index,
            Source = Path.Combine(fixture, "list-scale", "inputs", index.ToString()),
            Destination = Path.Combine(fixture, "list-scale", "outputs", index.ToString())
        }).ToArray();
        var list = (ListBox)window.FindName("PairsList");
        try
        {
            await store.UpdateAsync(s => s with { Pairs = profiles, GroupPairs = false, CompactPairs = true, MiniPairs = false });
            await LayoutAsync(window);
            if (model.Pairs.Count != profileCount) throw new InvalidOperationException("The view model did not load all 1200 temporary profiles.");
            CheckDensity("flat compact", list, profileCount);
            list.ScrollIntoView(model.Pairs[^1]);
            await LayoutAsync(window);
            if (!Program.Children<ListBoxItem>(list).Any(item => ReferenceEquals(item.DataContext, model.Pairs[^1])))
                throw new InvalidOperationException("The final profile could not be reached in the flat list.");
            CheckDensity("flat compact at end", list, profileCount);

            await store.UpdateAsync(s => s with { GroupPairs = true });
            await LayoutAsync(window);
            var group = model.Pairs[0].FolderGroup;
            if (!group.IsGroup || group.Expanded) throw new InvalidOperationException("The test group should start collapsed.");
            CheckDensity("group collapsed", list, profileCount, minimum: 0);

            group.Expanded = true;
            if (WindowMotion.Enabled) await Task.Delay(TimeSpan.FromMilliseconds(350));
            await LayoutAsync(window);
            CheckDensity("group expanded compact", list, profileCount);

            await store.UpdateAsync(s => s with { CompactPairs = false });
            await LayoutAsync(window);
            CheckDensity("group expanded detailed", list, profileCount);

            await store.UpdateAsync(s => s with { CompactPairs = true, MiniPairs = true });
            await LayoutAsync(window);
            CheckDensity("group expanded mini", list, profileCount);
        }
        finally
        {
            await store.UpdateAsync(_ => original);
            await LayoutAsync(window);
        }
    }

    private static void CheckDensity(string name, ListBox list, int total, int minimum = 1)
    {
        var managed = GC.GetTotalMemory(forceFullCollection: true);
        using var process = Process.GetCurrentProcess();
        var visualRowCount = Program.Children<ListBoxItem>(list).Count();
        Console.WriteLine($"LIST SCALE {name}: {visualRowCount}/{total} row controls, managed={managed / 1048576d:F1} MiB, private={process.PrivateMemorySize64 / 1048576d:F1} MiB");
        if (visualRowCount < minimum || visualRowCount >= 100)
            throw new InvalidOperationException($"Unexpected row control count for {name}: {visualRowCount}/{total}.");
    }

    private static async Task LayoutAsync(Window window)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }
}
