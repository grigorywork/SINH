using System.Windows;

namespace Sinh.App;

public sealed partial class MainViewModel
{
    public PairListPresentation List { get; }
    public AsyncCommand ToggleView { get; }
    public AsyncCommand ToggleGrouping { get; }
    public AsyncCommand Remove { get; }
    private async Task ChangeViewAsync(bool grouping)
    {
        await Store.UpdateAsync(s => grouping ? s with { GroupPairs = !s.GroupPairs } : s with
        { CompactPairs = !s.MiniPairs, MiniPairs = s.CompactPairs && !s.MiniPairs });
        Load(Store.Current);
    }
    internal bool CanEditPairOptions => !Busy && !BatchActive && !DialogOpen;

    internal Task EditFileTypesAsync(PairViewModel row) => RunPairOptionAsync(async () =>
    {
        var window = new FileTypesWindow(row.Pair.IncludedExtensions) { Owner = System.Windows.Application.Current.MainWindow };
        if (window.ShowDialog() != true) return;
        var selection = window.Selection;
        if (selection.SequenceEqual(row.Pair.IncludedExtensions, StringComparer.OrdinalIgnoreCase)) return;
        await Store.UpdateAsync(s => s with
        {
            Pairs = s.Pairs.Select(p => p.Id == row.Pair.Id ? p with { IncludedExtensions = selection, ApprovedRoots = null } : p).ToArray()
        });
        Load(Store.Current);
        row.Status = "Нужен ручной запуск после изменения настроек";
    });

    internal async Task RunPairOptionAsync(Func<Task> action)
    {
        if (!CanEditPairOptions) return;
        dialogOpen = true;
        RefreshCommands();
        try { await action(); }
        finally { dialogOpen = false; RefreshCommands(); }
    }

    internal void OpenMirrorHistory(PairViewModel row, Sinh.Core.MirrorRun mirror)
    {
        if (CanEditPairOptions) ShowModal(new HistoryWindow(row.Pair, Store.Current.HistoryLimitMiB * 1048576, mirror));
    }

    private async Task RemoveSelectedAsync()
    {
        if (Selected is not { } row) return;
        dialogOpen = true; RefreshCommands();
        try { await FolderPairRemoval.RemoveAsync(System.Windows.Application.Current.MainWindow, Store, row.Pair); }
        finally { dialogOpen = false; RefreshCommands(); }
    }
}
