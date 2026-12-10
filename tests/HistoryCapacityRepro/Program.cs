using Sinh.Core;

const int limit = 100;
var fixture = Directory.CreateTempSubdirectory("sithi-history-capacity-");
try
{
    var data = Path.Combine(fixture.FullName, "data");
    var plans = new List<(SyncPlan Plan, string Target)>();
    for (var index = 0; index < 2; index++)
    {
        var from = fixture.CreateSubdirectory("source-" + index).FullName;
        var to = fixture.CreateSubdirectory("target-" + index).FullName;
        File.WriteAllText(Path.Combine(from, "report.txt"), new string('n', 75));
        var target = Path.Combine(to, "report.txt");
        File.WriteAllText(target, new string('o', 75));
        var request = new SyncRequest(Guid.NewGuid(), from, to);
        plans.Add((await new ComparisonService().CompareAsync(request), target));
    }
    using var gate = new Barrier(2);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
    var copies = plans.Select(item => Task.Run(async () =>
    {
        var progress = new CapacityBarrier(gate, deadline.Token);
        var options = new ExecutionOptions(HistoryLimitBytes: limit) { HistoryCapacityProgress = progress };
        try
        {
            await new SyncExecutor(new(data)).ApplyAsync(item.Plan, options, token: deadline.Token);
            return (Outcome: "copied", progress.Observed, OldTarget: File.ReadAllText(item.Target)[0] == 'o');
        }
        catch (IOException ex) when (ex.Message.Contains("История заполнена", StringComparison.Ordinal))
        {
            return (Outcome: "quota", progress.Observed, OldTarget: File.ReadAllText(item.Target)[0] == 'o');
        }
    }, deadline.Token)).ToArray();
    var results = await Task.WhenAll(copies);
    var actual = new HistoryStore(data).GetCapacity(limit).UsedBytes;
    foreach (var result in results.OrderBy(result => result.Outcome))
        Console.WriteLine($"{result.Outcome}, preflight used {result.Observed}, old destination {result.OldTarget}");
    Console.WriteLine($"History limit {limit}, archived {actual}");
    if (args is ["--expect-overflow"])
    {
        if (actual != 150 || results.Any(result => result.Observed != 0 || result.Outcome != "copied"))
            throw new InvalidOperationException("The shared quota defect did not reproduce.");
        Console.WriteLine("REPRO: two 75-byte history writes exceeded the shared 100-byte limit.");
        return;
    }
    if (actual > limit) throw new InvalidOperationException("REPRO: both pairs passed the same preflight and exceeded the shared history limit.");
    if (results.Count(result => result.Outcome == "copied") != 1 ||
        results.Count(result => result.Outcome == "quota" && result.OldTarget) != 1)
        throw new InvalidOperationException("Expected one copy and one intact destination after quota rejection.");
    Console.WriteLine("PASS: one job reached the shared quota and the other preserved its original destination.");
}
finally { fixture.Delete(recursive: true); }

file sealed class CapacityBarrier(Barrier gate, CancellationToken token) : IProgress<HistoryCapacity>
{
    public long Observed { get; private set; } = -1;
    public void Report(HistoryCapacity value)
    {
        Observed = value.UsedBytes;
        gate.SignalAndWait(token);
    }
}
