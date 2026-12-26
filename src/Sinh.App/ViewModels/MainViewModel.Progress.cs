using Sinh.Core;

namespace Sinh.App;

public sealed partial class MainViewModel
{
    internal event Action? ActivityChanged;
    private int plannedCopies;
    internal bool WritingFiles { get; private set; }
    internal int PendingFiles { get; private set; }

    internal void BeginTransfer(int operations, int copies)
    {
        WritingFiles = operations > 0;
        plannedCopies = PendingFiles = copies;
        ActivityChanged?.Invoke();
    }

    internal void EndTransfer()
    {
        WritingFiles = false;
        plannedCopies = PendingFiles = 0;
        ActivityChanged?.Invoke();
    }

    private SyncProgress progress = new("", "");
    public double ProgressValue => progress.Total > 0 ? Math.Clamp(progress.Completed * 100d / progress.Total, 0, 100) : 0;
    public bool ProgressIndeterminate => progress.Total <= 0 && WindowMotion.Enabled;
    public bool SavingEnergy => WindowMotion.ConserveEnergy;
    internal void RefreshMotion()
    {
        Raise(nameof(ProgressIndeterminate));
        Raise(nameof(SavingEnergy));
    }
    public string ProgressInfo => progress.Stage == "Применение" ? Localizer.Format("ProgressOperations", progress.Completed, progress.Total) : progress.Total > 0 ? Localizer.Format("ProgressBytes", progress.Completed / 1048576d, progress.Total / 1048576d) : Localizer.Format("ProgressScan", progress.Completed / 1048576d);
    public void ReportProgress(SyncProgress value)
    {
        var previous = progress;
        progress = value;
        if (WritingFiles && value.CompletedCopies is int copies)
        {
            var remaining = plannedCopies - Math.Clamp(copies, 0, plannedCopies);
            if (remaining < PendingFiles)
            {
                PendingFiles = remaining;
                ActivityChanged?.Invoke();
            }
        }
        if (previous.Stage != value.Stage || previous.Path != value.Path || status != "StagePath" || HasError)
            SetStatus("StagePath", value.Stage, value.Path);
        if (previous.Total != value.Total || previous.Completed != value.Completed) Raise(nameof(ProgressValue));
        if ((previous.Total <= 0) != (value.Total <= 0)) Raise(nameof(ProgressIndeterminate));
        if (previous != value) Raise(nameof(ProgressInfo));
    }
}
