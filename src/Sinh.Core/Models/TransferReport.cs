namespace Sinh.Core;

public sealed record TransferredFile(string RelativePath, bool Updated, bool ToSource);

public sealed record TransferReport(DateTimeOffset CompletedAt, IReadOnlyList<TransferredFile> Files)
{
    public static TransferReport FromPlan(SyncPlan plan, DateTimeOffset completedAt, bool reversed = false) =>
        new(completedAt, plan.Operations.Where(o => o.Kind == OperationKind.CopyFile)
            .Select(o => new TransferredFile(o.RelativePath, o.Before != null, (o.Root == plan.Source.Root) != reversed))
            .ToArray());
}

public sealed record MirrorRun(Guid RunId, DateTimeOffset CompletedAt);
