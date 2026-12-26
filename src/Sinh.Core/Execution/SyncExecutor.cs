namespace Sinh.Core;

public sealed record ExecutionOptions(bool History = true, long HistoryLimitBytes = 4L * 1024 * 1024 * 1024, int SpeedLimitMiB = 0, Func<bool>? ContextAvailable = null, long MaxFileBytes = long.MaxValue, int MaxComponentLength = int.MaxValue, bool DestinationReadOnly = false, ArchiveTransferOptions? Archive = null)
{
    // Preserve the profile's original direction after applying a temporarily reversed plan.
    public bool ReverseBaseline { get; init; }
    public int HistoryRetentionDays { get; init; }
    public IProgress<HistoryCapacity>? HistoryCapacityProgress { get; init; }
}

public sealed class SyncExecutor
{
    private readonly StateStore store;
    private readonly JournalRecovery journalRecovery;

    public SyncExecutor(StateStore store)
    {
        this.store = store;
        journalRecovery = new(store);
    }

    public IReadOnlyList<string> RecoveryWarnings => journalRecovery.Warnings;
    public Task<int> RecoverAsync(CancellationToken token = default, Func<JournalState, bool>? contextAvailable = null) =>
        journalRecovery.RecoverAsync(token, contextAvailable);
    public Task PruneCompletedLogsAsync(int days, CancellationToken token = default) =>
        journalRecovery.PruneCompletedLogsAsync(days, token);

    public async Task<ConfirmedState> ApplyAsync(SyncPlan plan, ExecutionOptions? options = null, IProgress<SyncProgress>? progress = null, CancellationToken token = default)
    {
        options ??= new(); var request = plan.Request;
        void CheckContext() { if (options.ContextAvailable?.Invoke() == false) throw new IOException("Носитель отключён или на его месте появился другой диск. Операция остановлена."); }
        CheckContext();
        ValidatePlan(plan, options);
        var runId = Guid.NewGuid();
        await using var history = new OperationHistory(plan, options, store.DirectoryPath, runId);
        await history.PrepareAsync(token).ConfigureAwait(false);
        await using var lease = store.OpenPairLease(request.PairId);
        var run = runId.ToString("N"); var work = Path.Combine(store.DirectoryPath, "work", run);
        var journalPath = Path.Combine(store.DirectoryPath, "journal", "active", run + ".json");
        var journal = new JournalState(request.PairId, request.Source, request.Destination, "Подготовка", 0,
            plan.Operations.Count, null, SourceIdentity: request.SourceIdentity, DestinationIdentity: request.DestinationIdentity,
            TemporaryOwned: false) { WorkOwned = true };
        var workCleaned = false;
        string? temporary = null;
        var temporaryOwned = false;
        var transfer = new ArchiveTransfer(plan, options.Archive);
        ArchiveTransfer.Package? package = null;
        async Task PreparePackageAsync()
        {
            var path = Path.Combine(plan.Destination.Root, SyncScope.PackagePrefix + Guid.NewGuid().ToString("N") + ".tmp");
            package = await transfer.PrepareAsync(work, plan.Destination.Root, path, options, CheckContext, async () =>
            {
                journal = journal with { PackagePath = path, PackageOwned = true };
                await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
            }, progress, token).ConfigureAwait(false);
        }

        try
        {
            await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
            Directory.CreateDirectory(work);
            await VerifyTreesAsync(plan, progress, token).ConfigureAwait(false);
            var payloads = await PayloadSources.PrepareAsync(plan, work, options, progress, token).ConfigureAwait(false);
            if (payloads.Staged) await VerifyTreesAsync(plan, progress, token).ConfigureAwait(false);
            if (transfer.Next != null) await PreparePackageAsync().ConfigureAwait(false);
            var lastProgress = Environment.TickCount64;
            var completedCopies = 0;
            foreach (var operation in plan.Operations)
            {
                token.ThrowIfCancellationRequested(); PathRules.Root(request.Source); PathRules.Root(request.Destination);
                CheckContext();
                if (operation.Root != plan.Source.Root && operation.Root != plan.Destination.Root) throw new IOException("Операция вне разрешённых корней.");
                var target = PathRules.Under(operation.Root, operation.RelativePath);
                await VerifyEntryAsync(target, operation.Before, token).ConfigureAwait(false);
                journal = journal with { Stage = "Применение", TemporaryPath = null, TemporaryOwned = false, CurrentPath = target };
                if (operation.Kind != OperationKind.CopyFile)
                    await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
                if (operation.Kind == OperationKind.CopyFile)
                {
                    var entry = operation.After!;
                    if (package == null && transfer.Next == operation) await PreparePackageAsync().ConfigureAwait(false);
                    var packed = package?.ContainsNext(operation) == true;
                    temporary = Path.Combine(Path.GetDirectoryName(target)!, ".sinh-" + Guid.NewGuid().ToString("N") + ".tmp");
                    temporaryOwned = false;
                    async Task ClaimTemporaryAsync()
                    {
                        temporaryOwned = true;
                        journal = journal with { TemporaryPath = temporary, TemporaryOwned = true };
                        await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
                    }

                    if (packed)
                    {
                        using var input = package!.OpenNext(operation);
                        await VerifiedCopy.ToFileAsync(input, temporary, entry, operation.SourceRelativePath!, 0, progress,
                            "Распаковка файлов", token, ClaimTemporaryAsync).ConfigureAwait(false);
                    }
                    else
                    {
                        await VerifiedCopy.CopyAsync(payloads.Files[operation], temporary, entry, options.SpeedLimitMiB,
                            progress, "Копирование", token, ClaimTemporaryAsync).ConfigureAwait(false);
                    }
                    var check = await TreeScanner.ReadFileAsync(temporary, entry.RelativePath, token).ConfigureAwait(false);
                    if (!entry.SameContent(check)) throw new IOException("Целевая копия не прошла проверку SHA256.");
                    await history.PreserveAsync(operation, target, token).ConfigureAwait(false);
                    await VerifyEntryAsync(target, operation.Before, token).ConfigureAwait(false); PathRules.RejectLinks(target);
                    if (packed)
                    {
                        var source = PathRules.Under(operation.SourceRoot!, operation.SourceRelativePath!);
                        var current = await TreeScanner.ReadFileAsync(source, entry.RelativePath, token).ConfigureAwait(false);
                        if (!entry.SameContent(current)) throw SharedFile.Changed(source);
                    }
                    File.SetLastWriteTimeUtc(temporary, entry.LastWriteUtc);
                    token.ThrowIfCancellationRequested(); CheckContext();
                    try { File.Move(temporary, target, operation.Before != null); }
                    catch (IOException ex) when (SharedFile.IsLocked(ex))
                    { throw new IOException("Программа заблокировала замену файла назначения: " + target, ex); }
                    temporary = null;
                    temporaryOwned = false;
                    if (package?.Complete == true)
                    {
                        package.Dispose();
                        package = null;
                        CheckContext();
                        PathRules.RejectLinks(journal.PackagePath!);
                        File.Delete(journal.PackagePath!);
                        journal = journal with { PackagePath = null, PackageOwned = false };
                    }
                }
                else if (operation.Kind == OperationKind.DeleteFile)
                {
                    await history.PreserveAsync(operation, target, token).ConfigureAwait(false);
                    await VerifyEntryAsync(target, operation.Before, token).ConfigureAwait(false); token.ThrowIfCancellationRequested(); CheckContext(); File.Delete(target);
                }
                else if (operation.Kind == OperationKind.DeleteDirectory) Directory.Delete(target, false);
                else Directory.CreateDirectory(target);
                journal = journal with { Completed = journal.Completed + 1, TemporaryPath = null, TemporaryOwned = false };
                await StateStore.AtomicJsonAsync(journalPath, journal, token).ConfigureAwait(false);
                if (operation.Kind == OperationKind.CopyFile) completedCopies++;
                if (journal.Completed == 1 || journal.Completed == journal.Total || Environment.TickCount64 - lastProgress >= 100)
                {
                    progress?.Report(new("Применение", operation.RelativePath, journal.Completed, journal.Total)
                    { CompletedCopies = completedCopies });
                    lastProgress = Environment.TickCount64;
                }
            }
            CheckContext();
            var (a, b) = await new ComparisonService().ScanPairAsync(request, progress, token).ConfigureAwait(false);
            // Replanning must be empty. Otherwise do not advance the confirmed baseline.
            if (new SyncPlanner().BuildScanned(request, a, b).Operations.Count != 0) throw new IOException("Папки изменились до завершения проверки. Сверьте их повторно; база не обновлена.");
            var confirmedAt = DateTimeOffset.UtcNow;
            var state = options.ReverseBaseline
                ? new ConfirmedState(SyncPlanner.Fingerprint(request.ReverseDirection()), b, a, confirmedAt, runId)
                : new ConfirmedState(plan.Fingerprint, a, b, confirmedAt, runId);
            await store.SaveAsync(request.PairId, state, token).ConfigureAwait(false);
            await StateStore.AtomicJsonAsync(journalPath, journal with { Stage = "Завершено", TemporaryPath = null }, CancellationToken.None).ConfigureAwait(false);
            workCleaned = journalRecovery.TryRemoveOwnedWork(work);
            if (workCleaned) journalRecovery.Archive(journalPath);
            await history.CompleteAsync(token, journalRecovery.AddWarning).ConfigureAwait(false);
            return state;
        }
        catch (Exception ex)
        {
            await StateStore.AtomicJsonAsync(journalPath, journal with { Stage = ex is OperationCanceledException ? "Отменено" : "Не завершено", TemporaryPath = temporary, TemporaryOwned = temporaryOwned, Error = ex.Message }, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            package?.Dispose();
            void Clean(string path, Action remove)
            {
                try { PathRules.RejectLinks(path); remove(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { journalRecovery.AddWarning(ex.Message); }
            }
            if (options.ContextAvailable?.Invoke() != false)
            {
                if (temporaryOwned && temporary != null) Clean(temporary, () => File.Delete(temporary));
                if (journal.PackageOwned && journal.PackagePath is { } path) Clean(path, () => File.Delete(path));
            }
            if (!workCleaned) journalRecovery.TryRemoveOwnedWork(work);
        }
    }
    private void ValidatePlan(SyncPlan plan, ExecutionOptions options)
    {
        var request = plan.Request;
        PathRules.ValidatePair(request.Source, request.Destination);
        if (options.DestinationReadOnly && plan.Operations.Count > 0)
            throw new IOException("Носитель назначения доступен только для чтения.");

        var types = FileTypeFilter.Create(request.IncludedExtensions);
        foreach (var operation in plan.Operations)
        {
            if (types != null && (operation.Kind is OperationKind.CopyFile or OperationKind.DeleteFile) && !types.Contains(Path.GetExtension(operation.RelativePath)))
                throw new IOException("Операция затрагивает файл вне выбранных типов: " + operation.RelativePath);
            if (operation.Kind == OperationKind.CopyFile && operation.Bytes > options.MaxFileBytes)
                throw new IOException("Файл превышает ограничение файловой системы назначения: " + operation.RelativePath);
            if (operation.Kind is OperationKind.CopyFile or OperationKind.CreateDirectory &&
                operation.RelativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(component => component.Length > options.MaxComponentLength))
                throw new IOException("Имя превышает ограничение файловой системы назначения: " + operation.RelativePath);
        }

        SyncScope.ValidateInternalDirectory(request, store.DirectoryPath);
        if (plan.Fingerprint != SyncPlanner.Fingerprint(request)) throw new IOException("План не соответствует настройкам пары.");
    }

    private async Task VerifyTreesAsync(SyncPlan plan, IProgress<SyncProgress>? progress, CancellationToken token)
    {
        var (a, b) = await new ComparisonService().ScanPairAsync(plan.Request, progress, token).ConfigureAwait(false);
        if (!a.SameScan(plan.Source) || !b.SameScan(plan.Destination)) throw new IOException("Папки изменились после сравнения. Постройте новый план; ничего не применено.");
    }
    internal static async Task VerifyEntryAsync(string path, Entry? expected, CancellationToken token)
    {
        PathRules.RejectLinks(path);
        if (expected == null)
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Вместо свободного пути появился файл или папка: " + path);
            return;
        }
        if (expected.Directory) { if (!Directory.Exists(path)) throw new IOException("Папка исчезла: " + path); }
        else
        {
            var current = await TreeScanner.ReadFileAsync(path, expected.RelativePath, token).ConfigureAwait(false);
            if (!expected.SameContent(current)) throw new IOException("Файл изменился после сравнения: " + path);
        }
    }
}
