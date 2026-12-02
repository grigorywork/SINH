using System.Security.Cryptography;
using System.Text;

namespace Sinh.Core;

public sealed class SyncPlanner
{
    public static string Fingerprint(SyncRequest r)
    {
        var scope = string.Join('\n', r.SourceIdentity ?? Path.GetFullPath(r.Source), r.DestinationIdentity ?? Path.GetFullPath(r.Destination),
            r.Mode, r.AllowDeletes, string.Join('\n', r.Exclusions ?? []));
        if (r.IncludedExtensions is { Length: > 0 })
            scope = "file-types\n" + string.Join(',', FileTypeFilter.Normalize(r.IncludedExtensions)) + "\n" + scope;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    public SyncPlan Build(SyncRequest request, TreeSnapshot a, TreeSnapshot b, ConfirmedState? baseline = null)
    {
        PathRules.ValidatePair(a.Root, b.Root);
        if (FileTypeFilter.Create(request.IncludedExtensions) is { } types)
        {
            a = TreePolicy.FilterTypes(a, types);
            b = TreePolicy.FilterTypes(b, types);
        }
        (a, b) = TreePolicy.ProtectUnavailablePaths(a, b);
        return BuildScanned(request, a, b, baseline);
    }

    internal SyncPlan BuildScanned(SyncRequest request, TreeSnapshot a, TreeSnapshot b, ConfirmedState? baseline = null)
    {
        var fingerprint = Fingerprint(request);
        if (baseline?.Fingerprint != fingerprint) baseline = null;
        if (baseline != null)
            baseline = baseline with
            {
                Source = TreePolicy.WithoutOfficeLocks(baseline.Source),
                Destination = TreePolicy.WithoutOfficeLocks(baseline.Destination)
            };
        var desired = request.Mode switch
        {
            SyncMode.Updates or SyncMode.Mirror => OneWayMerge.Build(request, a, b),
            SyncMode.TwoWay => TwoWayMerge.Build(request, a, b, baseline),
            _ => throw new ArgumentOutOfRangeException(nameof(request.Mode))
        };
        var operations = new List<Operation>();
        if (request.Mode == SyncMode.TwoWay) operations.AddRange(OperationPlanner.Build(a, desired.Entries));
        operations.AddRange(OperationPlanner.Build(b, desired.Entries));
        return new(request, a, b, operations, desired.Conflicts, baseline != null && !b.SameContent(baseline.Destination), fingerprint)
        {
            SourceBytes = a.Entries.Values.Where(e => !e.Directory).Sum(e => e.Length),
            DestinationBytes = b.Entries.Values.Where(e => !e.Directory).Sum(e => e.Length)
        };
    }
}
