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
        var selection = await DesktopUi.Types(row.Pair.IncludedExtensions);
        if (selection == null) return;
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

    internal Task OpenMirrorHistory(PairViewModel row, Sinh.Core.MirrorRun mirror)
    {
        return CanEditPairOptions ? ShowModal(() => DesktopUi.History(row.Pair, Store.Current.HistoryLimitMiB * 1048576, mirror)) : Task.CompletedTask;
    }

    private async Task RemoveSelectedAsync()
    {
        if (Selected is not { } row) return;
        dialogOpen = true; RefreshCommands();
        try { await DesktopUi.Remove(Store, row.Pair); }
        finally { dialogOpen = false; RefreshCommands(); }
    }
}
