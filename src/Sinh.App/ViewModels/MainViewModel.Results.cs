using Sinh.Core;

namespace Sinh.App;

public sealed partial class MainViewModel
{
    // Keep only identifiers and counters. File lists are fetched on demand.
    internal sealed record Receipt(Guid PairId, string Name, DateTimeOffset CompletedAt);
    private readonly List<Receipt> receipts = [];
    internal IReadOnlyList<Receipt> Receipts => receipts;
    public int AddedFiles { get; private set; }
    public int UpdatedFiles { get; private set; }
    public int DeletedItems { get; private set; }
    private int completedPairs;
    public string ResultCaption => Localizer.Format("SynchronizedPairs", completedPairs);
    public bool HasResult => completedPairs > 0;
    public bool HasPairs => Pairs.Count > 0;
    public bool ShowList => HasPairs && !HasResult;
    public bool CanEject => CanEditPairOptions && hasBoundVolumes;
    private bool hasBoundVolumes;

    internal void RecordTransfer(PairViewModel row, DateTimeOffset confirmedAt, int added, int updated, int deleted)
    {
        if (!BatchActive || !Store.Current.ShowSyncSummary) return;
        if (added + updated > 0) receipts.Add(new(row.Pair.Id, row.Name, confirmedAt));
        AddedFiles += added;
        UpdatedFiles += updated;
        DeletedItems += deleted;
    }

    private void PublishResult(int count)
    {
        completedPairs = count;
        Raise(nameof(AddedFiles));
        Raise(nameof(UpdatedFiles));
        Raise(nameof(DeletedItems));
        Raise(nameof(ResultCaption));
        Raise(nameof(ShowList));
        Raise(nameof(HasResult));
    }

    internal void DismissResult()
    {
        receipts.Clear();
        AddedFiles = UpdatedFiles = DeletedItems = 0;
        if (!HasResult) return;
        completedPairs = 0;
        Raise(nameof(HasResult));
        Raise(nameof(ShowList));
    }
}
