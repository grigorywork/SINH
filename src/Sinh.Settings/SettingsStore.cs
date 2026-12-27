using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sinh.Settings;

public sealed class SettingsStore : IDisposable
{
    private readonly string path;
    private readonly SemaphoreSlim gate = new(1);
    private readonly object pendingLock = new();
    private readonly List<Task> pending = [];
    // Only fresh profiles use the new palette. Deserialization keeps existing preferences.
    private AppSettings current = new() { Appearance = new Appearance().WithSithiStyle() };
    private bool preserveBackup;
    public AppSettings Current => Volatile.Read(ref current);
    public string? RecoveryMessage { get; private set; }
    public event EventHandler<AppSettings>? Changed;
    public static readonly JsonSerializerOptions Json = CreateJson();
    public SettingsStore(string path) => this.path = path;
    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions { WriteIndented = true, PropertyNameCaseInsensitive = true };
        options.Converters.Add(new LenientEnumConverter<Theme>());
        options.Converters.Add(new LenientEnumConverter<UsbSide>());
        options.Converters.Add(new LenientEnumConverter<SyncMode>());
        options.Converters.Add(new LenientEnumConverter<CloseBehavior>());
        return options;
    }
    public Task LoadAsync() => Task.Run(LoadCoreAsync);
    private async Task LoadCoreAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            RecoveryMessage = null; preserveBackup = false;
            if (!File.Exists(path)) return;
            try
            {
                await using var file = File.OpenRead(path);
                var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(file, Json).ConfigureAwait(false);
                if (loaded == null || loaded.SchemaVersion > AppSettings.CurrentSchema) throw new JsonException("Unsupported schema");
                Volatile.Write(ref current, Validate(loaded));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                var recovery = path + ".recovery-" + Guid.NewGuid().ToString("N");
                File.Copy(path, recovery, false);
                RecoveryMessage = "Повреждённые или более новые настройки сохранены: " + recovery;
                preserveBackup = true;
                Volatile.Write(ref current, new());
            }
        }
        finally { gate.Release(); }
        Changed?.Invoke(this, Current);
    }
    public bool HasPendingSaves { get { lock (pendingLock) return pending.Any(t => !t.IsCompleted); } }
    public Task FlushAsync() { lock (pendingLock) return Task.WhenAll(pending.ToArray()); }
    public Task RemovePairsAsync(IEnumerable<Guid> ids) => UpdateAsync(settings =>
    {
        var removed = ids.ToHashSet();
        return settings with { Pairs = settings.Pairs.Where(pair => !removed.Contains(pair.Id)).ToArray() };
    });
    public async Task<(int Updated, int Unavailable)> SetAutoOnConnectForPairsAsync(bool enabled, Guid? systemVolumeId)
    {
        var updated = 0;
        var unavailable = 0;
        await UpdateAsync(settings =>
        {
            var pairs = settings.Pairs.Select(pair =>
            {
                if (pair.AutoOnConnect == enabled) return pair;
                var volumeId = pair.UsbSide == UsbSide.Source ? pair.SourceVolumeId : pair.UsbId;
                var relativePath = pair.UsbSide == UsbSide.Source ? pair.SourceRelativePath : pair.UsbRelativePath;
                if (enabled && (systemVolumeId is not { } system || system == Guid.Empty ||
                    volumeId is not { } id || id == Guid.Empty || id == system || relativePath == null))
                {
                    unavailable++;
                    return pair;
                }

                updated++;
                return pair with { AutoOnConnect = enabled };
            }).ToArray();
            return updated > 0 ? settings with { Pairs = pairs } : settings;
        }).ConfigureAwait(false);
        return (updated, unavailable);
    }

    public Task UpdateAsync(Func<AppSettings, AppSettings> update)
    {
        lock (pendingLock)
        {
            pending.RemoveAll(t => t.IsCompleted);
            // Queue saves in submission order, including when the previous save failed.
            var previous = pending.Count == 0 ? Task.CompletedTask : pending[^1];
            var task = previous.ContinueWith(_ => UpdateCoreAsync(update), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            pending.Add(task);
            return task;
        }
    }
    private async Task UpdateCoreAsync(Func<AppSettings, AppSettings> update)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        AppSettings next;
        try
        {
            var previous = Current;
            next = Validate(update(previous), previous);
            if (next == previous && File.Exists(path) && !preserveBackup) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(file, next, Json).ConfigureAwait(false);
                    await file.FlushAsync().ConfigureAwait(false);
                    file.Flush(true);
                }
                if (File.Exists(path) && !preserveBackup) File.Copy(path, path + ".bak", true);
                File.Move(temp, path, true);
                Volatile.Write(ref current, next);
                preserveBackup = false;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        finally { gate.Release(); }
        Changed?.Invoke(this, next);
    }
    private static AppSettings Validate(AppSettings x, AppSettings? previous = null)
    {
        var a = x.Appearance ?? new();
        return x with
        {
            SchemaVersion = AppSettings.CurrentSchema,
            Appearance = a with
            {
                Language = a.Language == "en" ? "en" : "ru",
                Scale = a.Scale is .85 or 1 or 1.15 ? a.Scale : 1,
                Font = string.IsNullOrWhiteSpace(a.Font) ? "System" : a.Font,
                Transparency = double.IsFinite(a.Transparency) ? Math.Clamp(a.Transparency, 0, 100) : 50,
                Frost = double.IsFinite(a.Frost) ? Math.Clamp(a.Frost, 0, 100) : 0
            },
            Pairs = FreezePairs(x.Pairs, previous),
            MaxParallelFiles = 1, // This release applies operations sequentially.
            SpeedLimitMiB = Math.Clamp(x.SpeedLimitMiB, 0, 10240),
            MiniPairs = x.CompactPairs && x.MiniPairs,
            ArchiveMinimumFiles = Math.Clamp(x.ArchiveMinimumFiles, 1, 1000000),
            ArchiveMinimumMiB = Math.Clamp(x.ArchiveMinimumMiB, 1, 1048576),
            ScanMinutes = Math.Clamp(x.ScanMinutes, 1, 1440),
            LogDays = Math.Clamp(x.LogDays, 1, 3650),
            ConfigurationBackupDays = x.ConfigurationBackupDays is 0 or 1 or 3 or 10 or 30 ? x.ConfigurationBackupDays : 0,
            HistoryLimitMiB = Math.Clamp(x.HistoryLimitMiB, 16, 1048576),
            HistoryRetentionDays = Math.Clamp(x.HistoryRetentionDays, 0, 3650)
        };
    }
    private static IReadOnlyList<FolderPair> FreezePairs(IReadOnlyList<FolderPair>? pairs, AppSettings? previous)
    {
        if (previous != null && ReferenceEquals(pairs, previous.Pairs)) return previous.Pairs;
        var prior = previous?.Pairs.ToDictionary(p => p.Id) ?? [];
        var result = (pairs ?? []).Where(p => p != null && p.Id != Guid.Empty).DistinctBy(p => p.Id).Select(p =>
        {
            prior.TryGetValue(p.Id, out var old);
            if (ReferenceEquals(p, old)) return p;
            var exclusions = old != null && ReferenceEquals(p.Exclusions, old.Exclusions) ? old.Exclusions : Array.AsReadOnly((p.Exclusions ?? []).Where(e => e != null).ToArray());
            var included = old != null && ReferenceEquals(p.IncludedExtensions, old.IncludedExtensions)
                ? old.IncludedExtensions : Array.AsReadOnly((p.IncludedExtensions ?? []).ToArray());
            var valid = !string.IsNullOrWhiteSpace(p.Source) && !string.IsNullOrWhiteSpace(p.Destination);
            var calendar = p.Calendar is { FirstDay.Year: >= 2000 and <= 9998 } agenda && Enum.IsDefined(agenda.Frequency) ? agenda : null;
            var lastCalendarDay = calendar != null && p.LastCalendarDay is { Year: <= 9998 } last && last >= calendar.FirstDay ? last : (DateOnly?)null;
            return p with
            {
                Name = string.IsNullOrWhiteSpace(p.Name) ? "Новая пара" : p.Name,
                Source = p.Source ?? "", Destination = p.Destination ?? "", Exclusions = exclusions, IncludedExtensions = included,
                IntervalMinutes = Math.Clamp(p.IntervalMinutes, 0, 10080), Calendar = calendar, LastCalendarDay = lastCalendarDay,
                Paused = p.Paused || !valid, ApprovedRoots = valid ? p.ApprovedRoots : null
            };
        }).ToArray();
        return Array.AsReadOnly(result);
    }
    public void Dispose() { Changed = null; gate.Dispose(); }
}

internal sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse<T>(reader.GetString(), true, out var value) && Enum.IsDefined(value)) return value;
        if (reader.TokenType == JsonTokenType.Number) { reader.TryGetInt32(out _); return default; }
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
        return default;
    }
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
