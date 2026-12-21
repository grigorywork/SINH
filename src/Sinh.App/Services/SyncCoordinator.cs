using System.Windows;
using Sinh.Core;

namespace Sinh.App;

internal sealed class SyncCoordinator : IDisposable
{
    private readonly MainViewModel model;
    private readonly StateStore stateStore;
    private TaskCompletionSource completion = Completed();
    public Task Completion => completion.Task;
    internal Task<TransferReport?> LoadTransferAsync(Guid pairId) => Task.Run(() => stateStore.LoadTransferAsync(pairId));
    internal Task<MirrorRun?> LoadMirrorAsync(Guid pairId) => Task.Run(() => stateStore.LoadMirrorAsync(pairId));
    private static TaskCompletionSource Completed() { var source = new TaskCompletionSource(); source.SetResult(); return source; }
    private CancellationTokenSource? cancellation;
    private long? warnedHistoryLimit;
    public SyncCoordinator(MainViewModel model, StateStore? stateStore = null)
    {
        this.stateStore = stateStore ?? new(App.DataDirectory);
        this.model = model;
        model.RunPair = async (pair, apply) => await RunAsync(pair, apply) == SyncRunResult.Completed;
        model.CancelRun = () => cancellation?.Cancel();
        model.RefreshCommands();
        model.Store.Changed += SettingsChanged;
        model.SelectionSynchronized += NotifySelectionSynchronized;
    }
    private static void NotifySelectionSynchronized(int count) =>
        ((App)System.Windows.Application.Current).Notify("Всё синхронизировано", Localizer.Format("SynchronizedPairs", count), "success");
    private void ReportHistoryCapacity(HistoryCapacity capacity)
    {
        if (!capacity.NearLimit)
        {
            warnedHistoryLimit = null;
            return;
        }
        if (warnedHistoryLimit == capacity.LimitBytes && !capacity.WouldExceed) return;
        warnedHistoryLimit = capacity.LimitBytes;
        var message = Localizer.Format(capacity.WouldExceed ? "HistoryWouldExceed" : "HistoryNearLimit",
            Localizer.FileSize(capacity.UsedBytes), Localizer.FileSize(capacity.LimitBytes), Localizer.FileSize(capacity.IncomingBytes));
        ((App)System.Windows.Application.Current).Notify("История и восстановление", message, "warning");
    }
    private void SettingsChanged(object? sender, Sinh.Settings.AppSettings settings)
    {
        System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (model.ActivePairId is { } id && model.Store.Current.Pairs.FirstOrDefault(p => p.Id == id)?.Paused == true) cancellation?.Cancel();
        });
    }
    internal Task<SyncRunResult> RunAutomaticAsync(Sinh.Settings.FolderPair scheduled)
    {
        if (model.Busy || model.BatchActive || model.DialogOpen) return Task.FromResult(SyncRunResult.Deferred);
        var pair = model.Pairs.FirstOrDefault(p => p.Pair.Id == scheduled.Id);
        if (pair == null || !BackgroundScheduler.IsEnabled(scheduled) ||
            !ReferenceEquals(scheduled, model.Store.Current.Pairs.FirstOrDefault(p => p.Id == scheduled.Id))) return Task.FromResult(SyncRunResult.Deferred);
        return RunAsync(pair, true, scheduled);
    }
    private async Task<SyncRunResult> RunAsync(PairViewModel pair, bool apply, Sinh.Settings.FolderPair? scheduled = null)
    {
        if (model.Busy || model.DialogOpen) return SyncRunResult.Deferred;
        var automatic = scheduled != null;
        using var cts = new CancellationTokenSource(); cancellation = cts; completion = new(TaskCreationOptions.RunContinuationsAsynchronously); model.ActivePairId = pair.Pair.Id; model.Busy = true;
        Sinh.Settings.FolderPair? configured = null, resolved = null;
        var stage = "Подключение папок";
        try
        {
            pair.Status = "Сравнение…";
            configured = scheduled ?? model.Store.Current.Pairs.FirstOrDefault(p => p.Id == pair.Pair.Id);
            if (configured == null || (apply && configured.Paused)) { pair.Status = "На паузе"; return SyncRunResult.Skipped; }
            resolved = await Task.Run(() => WindowsVolumes.Resolve(configured));
            if (resolved == null) throw new System.IO.IOException("Настроенный носитель отключён.");
            await Task.Run(() => PairBoundaries.Validate(resolved, model.Store.Current.Pairs));
            pair.SetResolvedPaths(resolved.Source, resolved.Destination);
            var request = await Task.Run(() => SyncScope.ExcludeInternalDirectory(new SyncRequest(resolved.Id, PathRules.StableRoot(resolved.Source), PathRules.StableRoot(resolved.Destination), (SyncMode)(int)resolved.Mode, resolved.AllowDeletes, resolved.Exclusions.ToArray(), SourceIdentity: WindowsVolumes.StableSource(resolved), DestinationIdentity: WindowsVolumes.StableDestination(resolved), IncludedExtensions: resolved.IncludedExtensions.ToArray()), stateStore.DirectoryPath));
            var fingerprint = SyncPlanner.Fingerprint(request);
            if (automatic && resolved.ApprovedRoots != fingerprint) { pair.Status = "Нужен ручной запуск после изменения настроек"; return SyncRunResult.Skipped; }
            await Task.Run(() => new SyncExecutor(stateStore).RecoverAsync(contextAvailable: j => WindowsVolumes.CanRecover(j, model.Store.Current.Pairs)));
            model.ReportProgress(new("Сравнение…", ""));
            var progress = new Progress<SyncProgress>(value =>
            {
                if (ReferenceEquals(cancellation, cts)) model.ReportProgress(value);
            });
            var baseline = await Task.Run(() => stateStore.LoadAsync(request.PairId, cts.Token));
            // Older versions saved a reverse baseline briefly before putting it back in the approved direction.
            if (baseline != null && baseline.Fingerprint != fingerprint && resolved.ApprovedRoots == fingerprint &&
                request.Mode != SyncMode.TwoWay && baseline.Fingerprint == SyncPlanner.Fingerprint(request.ReverseDirection()))
                baseline = baseline with { Fingerprint = fingerprint, Source = baseline.Destination, Destination = baseline.Source };
            stage = "Сравнение";
            var plan = await Task.Run(() => new ComparisonService().CompareAsync(request, baseline, progress, cts.Token));
            pair.SetSizes(plan.SourceBytes, plan.DestinationBytes);
            pair.SetStatus("ChangeCount", plan.Operations.Count); model.Status = "Сравнение завершено. Пользовательские файлы не изменялись.";
            if (!apply)
            {
                var space = await Task.Run(() => StorageSpace.ForPlan(plan), cts.Token);
                CancelableDialog.Show(new PlanWindow(plan, false, resolved.Source, resolved.Destination, space), System.Windows.Application.Current.MainWindow, cts.Token);
                return SyncRunResult.Completed;
            }
            if (automatic && baseline != null && baseline.Fingerprint == plan.Fingerprint &&
                plan.Operations.Count == 0 && plan.Conflicts.Count == 0 && !plan.DestinationChanged &&
                plan.Source.SameScan(baseline.Source) && plan.Destination.SameScan(baseline.Destination))
            {
                pair.Status = "Готово";
                model.SetStatus("Изменений нет.");
                return SyncRunResult.Completed;
            }
            var reversed = false;
            if (PlanReviewPolicy.RequiresDirection(plan))
            {
                ((App)System.Windows.Application.Current).ShowMain();
                ((App)System.Windows.Application.Current).Notify("Изменения в копии", pair.Name, "conflict");
                // Local pairs also have volume IDs. Use USB labels only after checking the device.
                var usb = SafeEject.VolumeOf(resolved) != null &&
                    await Task.Run(() => SafeEject.ConnectedTargets([resolved]).Length == 1, cts.Token);
                var direction = new DirectionWindow(resolved.Source, resolved.Destination, usb ? resolved.UsbSide : null);
                if (CancelableDialog.Show(direction, System.Windows.Application.Current.MainWindow, cts.Token) != true) return SyncRunResult.Skipped;
                if (direction.UseDestination)
                {
                    reversed = true;
                    var reverse = request.ReverseDirection();
                    plan = await Task.Run(() => new ComparisonService().CompareAsync(reverse, progress: progress, cancellationToken: cts.Token));
                }
            }
            if (plan.Operations.Count > 0 && PlanReviewPolicy.RequiresReview(plan, automatic, resolved.ApprovedRoots, model.Store.Current.ShowPlanBeforeSync))
            {
                ((App)System.Windows.Application.Current).ShowMain();
                var space = await Task.Run(() => StorageSpace.ForPlan(plan), cts.Token);
                if (CancelableDialog.Show(new PlanWindow(plan, true, reversed ? resolved.Destination : resolved.Source, reversed ? resolved.Source : resolved.Destination, space), System.Windows.Application.Current.MainWindow, cts.Token) != true) return SyncRunResult.Skipped;
            }
            stage = "Применение";
            pair.Status = "Копирование…";
            var settings = model.Store.Current;
            Func<bool> mounted = () => WindowsVolumes.ContextMatches(resolved);
            var limits = await Task.Run(() => plan.Operations.Select(o => o.Root).Distinct(StringComparer.OrdinalIgnoreCase).Select(WindowsVolumes.GetLimits).ToArray());
            var maxBytes = limits.Length > 0 ? limits.Min(l => l.MaxFileBytes) : long.MaxValue; var maxName = limits.Length > 0 ? limits.Min(l => l.MaxComponentLength) : int.MaxValue;
            var archive = settings.ArchiveSmallFiles ? new ArchiveTransferOptions(settings.ArchiveMinimumFiles, settings.ArchiveMinimumMiB * 1048576L) : null;
            var options = new ExecutionOptions(resolved.History, settings.HistoryLimitMiB * 1048576, settings.SpeedLimitMiB,
                mounted, maxBytes, maxName, limits.Any(l => l.ReadOnly), archive)
            {
                ReverseBaseline = reversed,
                HistoryRetentionDays = settings.HistoryRetentionDays,
                HistoryCapacityProgress = new Progress<HistoryCapacity>(ReportHistoryCapacity)
            };
            var counts = model.TrackTransfer(plan.Operations);
            var state = await Task.Run(() => new SyncExecutor(stateStore).ApplyAsync(plan, options, progress, cts.Token));
            model.TrackTransfer([]);
            await model.Store.UpdateAsync(s => s with { Pairs = s.Pairs.Select(p => p.Id == request.PairId ? p with { LastSuccess = state.ConfirmedAt, ApprovedRoots = fingerprint } : p).ToArray() });
            try
            {
                if (plan.Operations.Count > 0) await Task.Run(async () =>
                {
                    if (counts.Added + counts.Updated > 0)
                        await stateStore.SaveTransferAsync(request.PairId, TransferReport.FromPlan(plan, state.ConfirmedAt, reversed));
                    if (request.Mode == SyncMode.Mirror && state.RunId is { } id && plan.Operations.Any(o => o.Before is { Directory: false }))
                        await stateStore.SaveMirrorAsync(request.PairId, new(id, state.ConfirmedAt));
                });
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                ((App)System.Windows.Application.Current).Notify("Ошибка", Localizer.T("Отчёт запуска сохранить не удалось.") + " " + ex.Message, "error");
            }
            if (!automatic) model.RecordTransfer(pair, state.ConfirmedAt, counts.Added, counts.Updated, counts.Deleted);
            model.SetStatus("SyncCompleted", plan.Operations.Count);
            pair.Status = "Готово";
            if (automatic && plan.Operations.Count > 0)
                ((App)System.Windows.Application.Current).Notify("Всё синхронизировано", Localizer.Format("PairOperations", pair.Name, plan.Operations.Count), "success");
            return SyncRunResult.Completed;
        }
        catch (OperationCanceledException)
        {
            pair.Status = pair.Pair.Paused ? "На паузе" : "Остановлено";
            model.Status = "Операция отменена.";
            return SyncRunResult.Skipped;
        }
        catch (Exception ex)
        {
            pair.Status = "Ошибка";
            var details = await SyncFailureReport.CaptureAsync(stateStore.DirectoryPath, configured ?? pair.Pair, resolved, stage, ex, model.Store.Current.LogDays);
            model.SetError(ex, details);
            ((App)System.Windows.Application.Current).Notify("Ошибка", Localizer.Error(ex), "error");
        }
        finally
        {
            if (model.WritingFiles) model.TrackTransfer([]);
            cancellation = null; model.ActivePairId = null; model.Busy = false; completion.TrySetResult();
        }
        return SyncRunResult.Failed;
    }
    public void Dispose()
    {
        model.Store.Changed -= SettingsChanged;
        model.SelectionSynchronized -= NotifySelectionSynchronized;
        cancellation?.Cancel();
        model.RunPair = null;
        model.CancelRun = null;
    }
}
