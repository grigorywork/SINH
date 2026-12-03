using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Sinh.App;
using Sinh.Settings;

internal static class AppearanceCycleAudit
{
    internal static async Task RunAsync(SettingsStore store, Window window, string fixture, Action<bool> setBattery)
    {
        var original = store.Current;
        var profiles = Enumerable.Range(0, 48).Select(index => new FolderPair
        {
            Name = "Пара " + index,
            Source = Path.Combine(fixture, "appearance-cycle", "inputs", index.ToString()),
            Destination = Path.Combine(fixture, "appearance-cycle", "outputs", index.ToString())
        }).ToArray();
        await store.UpdateAsync(s => s with { Pairs = profiles, GroupPairs = false });
        var savedProfiles = store.Current.Pairs;
        var retiredSurfaces = new List<WeakReference<Brush>>();

        try
        {
            for (var index = 0; index < 6; index++)
                await ApplyAsync(store, window, index, setBattery);
            Sample("warm", retiredSurfaces);

            for (var index = 0; index < 32; index++)
            {
                retiredSurfaces.Add(new((Brush)window.FindResource("Surface")));
                await ApplyAsync(store, window, index, setBattery);
                if (!ReferenceEquals(savedProfiles, store.Current.Pairs))
                    throw new InvalidOperationException("Cycling the appearance replaced the configured profiles.");
                if ((index + 1) % 8 == 0) Sample((index + 1).ToString(), retiredSurfaces);
            }
        }
        finally
        {
            setBattery(false);
            await store.UpdateAsync(_ => original);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private static async Task ApplyAsync(SettingsStore store, Window window, int index, Action<bool> setBattery)
    {
        var onBattery = index % 4 >= 2;
        var theme = index % 2 == 0 ? Theme.Graphite : Theme.WarmLight;
        setBattery(onBattery);
        await store.UpdateAsync(s => s with
        {
            Appearance = s.Appearance with { Theme = theme, Accent = "Theme", Glass = true }
        });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        if (WindowMotion.ConserveEnergy != onBattery)
            throw new InvalidOperationException("Repeated changes lost the background energy policy.");
        if (onBattery && !ReferenceEquals(window.Background, window.FindResource("Surface")))
            throw new InvalidOperationException("A repeated theme change restored glass in battery mode.");
    }

    private static void Sample(string label, List<WeakReference<Brush>> retiredSurfaces)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var managed = GC.GetTotalMemory(forceFullCollection: true);
        using var process = Process.GetCurrentProcess();
        var remaining = retiredSurfaces.Count(brush => brush.TryGetTarget(out _));
        Console.WriteLine($"THEME CYCLE {label}: retained surfaces={remaining}/{retiredSurfaces.Count}, managed={managed / 1048576d:F2} MiB, private={process.PrivateMemorySize64 / 1048576d:F2} MiB, handles={process.HandleCount}");
    }
}
