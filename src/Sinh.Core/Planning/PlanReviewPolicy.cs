namespace Sinh.Core;

public static class PlanReviewPolicy
{
    public static bool IsMassDeletion(SyncPlan plan) => plan.Deletes >= 10 || plan.Deletes >= 3 && plan.Deletes >= Math.Max(1, plan.Destination.Entries.Count) * .2;
    public static bool RequiresDirection(SyncPlan plan) =>
        plan.Request.Mode != SyncMode.TwoWay && plan.DestinationChanged &&
        (plan.Operations.Count > 0 || plan.Conflicts.Count > 0 || !plan.Source.SameContent(plan.Destination));
    public static bool RequiresReview(SyncPlan plan, bool automatic, string? approvedFingerprint, bool showManualPlan = false)
    {
        if (!automatic) return showManualPlan;
        return approvedFingerprint != plan.Fingerprint
            || RequiresDirection(plan)
            || plan.Conflicts.Count > 0
            || IsMassDeletion(plan);
    }
}
