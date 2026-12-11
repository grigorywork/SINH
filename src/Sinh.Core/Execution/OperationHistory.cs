namespace Sinh.Core;

/// <summary>Optional old versions and mandatory recovery copies for destructive steps that still feed later copies.</summary>
internal sealed class OperationHistory(SyncPlan plan, ExecutionOptions options, string dataDirectory, Guid runId) : IAsyncDisposable
{
    private readonly HistoryStore history = new(dataDirectory);
    private readonly HashSet<(string? Root, string? Path)> sources = options.History ? [] : plan.Operations
        .Where(o => o.Kind == OperationKind.CopyFile).Select(o => (o.SourceRoot, o.SourceRelativePath)).ToHashSet();
    private readonly List<HistoryEntry> safetyCopies = [];
    private HistoryStore.ArchiveSession? archive;

    private bool Preserves(Operation operation) =>
        operation.Before is { Directory: false } && (options.History || sources.Contains((operation.Root, operation.RelativePath)));

    internal async Task PrepareAsync(CancellationToken token)
    {
        if (options.HistoryRetentionDays <= 0 && options.HistoryCapacityProgress == null) return;
        long incoming = 0;
        foreach (var operation in plan.Operations)
        {
            token.ThrowIfCancellationRequested();
            if (Preserves(operation)) incoming = checked(incoming + operation.Before!.Length);
        }
        if (incoming == 0) return;
        await history.PruneExpiredAsync(options.HistoryRetentionDays, token).ConfigureAwait(false);
        if (options.HistoryCapacityProgress is { } progress)
            progress.Report(history.PrepareCapacity(options.HistoryLimitBytes, incoming, token));
    }

    internal async Task PreserveAsync(Operation operation, string target, CancellationToken token)
    {
        if (!Preserves(operation)) return;
        var safety = !options.History;
        var identity = operation.Root == plan.Source.Root ? plan.Request.SourceIdentity : plan.Request.DestinationIdentity;
        archive ??= await history.OpenArchiveSessionAsync(token).ConfigureAwait(false);
        var entry = await archive.AddAsync(plan.Request.PairId, target, operation.Before!, options.HistoryLimitBytes, token, identity, safety, runId).ConfigureAwait(false);
        if (safety) safetyCopies.Add(entry);
    }

    internal async Task CompleteAsync(CancellationToken token, Action<string> warning)
    {
        // Only after verified data and baseline commit. Cancellation/failure leaves recoverable entries in History.
        foreach (var entry in safetyCopies)
        {
            if (token.IsCancellationRequested) break;
            try { await history.DeleteAsync(entry).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warning(ex.Message); }
        }
    }

    public ValueTask DisposeAsync() => archive?.DisposeAsync() ?? ValueTask.CompletedTask;
}
