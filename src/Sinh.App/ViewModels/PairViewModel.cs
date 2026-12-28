using Sinh.Settings;

namespace Sinh.App;

public sealed class PairViewModel(FolderPair pair, Func<Task>? toggle = null) : Observable
{
    public FolderGroup FolderGroup { get; private set; } = new("pair:" + pair.Id, false);
    internal void SetGroup(FolderGroup group) { FolderGroup = group; Raise(nameof(FolderGroup)); }
    public string GroupPath => FolderGrouping.Parent(effectiveDestination ?? Pair.Destination);
    public string ModeCaption => Localizer.T(Pair.Mode switch { SyncMode.Mirror => "Зеркало", SyncMode.TwoWay => "Обмен", _ => "Обновления" });
    public bool IsRunning => status is "Сравнение…" or "Копирование…";
    public bool HasError => status == "Ошибка";
    public string SourcePath => effectiveSource ?? Pair.Source;
    public string DestinationPath => effectiveDestination ?? Pair.Destination;
    public string SourceLabel => CompactPath(SourcePath);
    public string DestinationLabel => CompactPath(DestinationPath);
    internal static string CompactPath(string path)
    {
        if (path.Length <= 36) return path;
        var root = System.IO.Path.GetPathRoot(path) ?? "";
        var tail = path.AsSpan(root.Length).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        var last = tail.LastIndexOf(System.IO.Path.DirectorySeparatorChar);
        if (last <= 0) return path;
        var parent = tail[..last].LastIndexOf(System.IO.Path.DirectorySeparatorChar);
        var start = parent >= 0 && tail.Length - parent < 30 ? parent : last;
        return string.Concat(root, "…", tail[start..]);
    }
    public string Arrow => Pair.Mode == SyncMode.TwoWay ? "↔" : "→";
    public string InlinePaths => (effectiveSource ?? Pair.Source) + (Pair.Mode == SyncMode.TwoWay ? " ↔ " : " → ") + (effectiveDestination ?? Pair.Destination);
    private (long Source, long Destination)? sizes;
    public string Sizes => sizes is { } value ? $"A {Localizer.FileSize(value.Source)} · B {Localizer.FileSize(value.Destination)}" : "";
    public string Details => Mode + "\n" + Paths + (sizes == null ? "" : "\n" + Sizes);
    internal void SetSizes(long source, long destination) => UpdateSizes((source, destination));
    private void UpdateSizes((long, long)? value)
    {
        if (sizes == value) return;
        sizes = value;
        Raise(nameof(Sizes)); Raise(nameof(Details));
    }
    public bool Included => !Pair.Paused;
    public AsyncCommand Toggle { get; } = new(toggle ?? (() => Task.CompletedTask));
    public void RefreshSelection() => Raise(nameof(Included));
    public FolderPair Pair { get; private set; } = pair;
    internal void UpdateRunMetadata(FolderPair value)
    {
        var lastChanged = Pair.LastSuccess != value.LastSuccess;
        Pair = value;
        if (lastChanged) Raise(nameof(Last));
    }
    public void Update(FolderPair value)
    {
        var wasPaused = Pair.Paused;
        if (Pair.Source != value.Source || Pair.Destination != value.Destination ||
            Pair.SourceVolumeId != value.SourceVolumeId || Pair.UsbId != value.UsbId ||
            Pair.SourceRelativePath != value.SourceRelativePath || Pair.UsbRelativePath != value.UsbRelativePath)
        {
            effectiveSource = effectiveDestination = null;
            UpdateSizes(null);
        }
        else if (!ReferenceEquals(Pair.Exclusions, value.Exclusions) || !ReferenceEquals(Pair.IncludedExtensions, value.IncludedExtensions)) UpdateSizes(null);
        Pair = value;
        RefreshSelection(); Raise(nameof(Name)); Raise(nameof(Paths)); Raise(nameof(InlinePaths)); Raise(nameof(SourcePath)); Raise(nameof(DestinationPath)); Raise(nameof(SourceLabel)); Raise(nameof(DestinationLabel)); Raise(nameof(Arrow)); Raise(nameof(Details)); Raise(nameof(Mode)); Raise(nameof(ModeCaption)); Raise(nameof(Last));
        if (value.Paused) Status = "На паузе"; else if (wasPaused) Status = "Готова к запуску";
    }
    public string Name => Pair.Name;
    private string? effectiveSource, effectiveDestination;
    public string Paths => (effectiveSource ?? Pair.Source) + (Pair.Mode == SyncMode.TwoWay ? "\n↔\n" : "\n↓\n") + (effectiveDestination ?? Pair.Destination);
    public void SetResolvedPaths(string a, string b)
    {
        if (a == (effectiveSource ?? Pair.Source) && b == (effectiveDestination ?? Pair.Destination)) return;
        effectiveSource = a; effectiveDestination = b; UpdateSizes(null);
        Raise(nameof(Paths)); Raise(nameof(InlinePaths)); Raise(nameof(SourcePath)); Raise(nameof(DestinationPath)); Raise(nameof(SourceLabel)); Raise(nameof(DestinationLabel)); Raise(nameof(Arrow)); Raise(nameof(Details)); Raise(nameof(GroupPath));
    }
    public string Mode => Localizer.T(Pair.Mode switch { SyncMode.Mirror => "Зеркало A → B", SyncMode.TwoWay => "Двусторонний обмен", _ => "Копирование обновлений A → B" });
    public string Last => Pair.LastSuccess?.ToLocalTime().ToString("g") ?? Localizer.T("Ещё не запускалась");
    private string status = pair.Paused ? "На паузе" : "Ручной запуск";
    private object?[] statusArgs = [];
    public string Status
    {
        get => Localizer.Format(status, statusArgs.ToArray());
        set
        {
            statusArgs = [];
            if (Set(ref status, value)) Raise(nameof(StatusKind));
        }
    }
    public string StatusKind => status switch
    {
        "Готово" => "Done",
        "Ошибка" => "Error",
        "На паузе" or "Остановлено" => "Paused",
        "ChangeCount" => "Changes",
        _ when IsRunning => "Working",
        _ => "Manual"
    };
    public void SetStatus(string key, params object?[] args) { status = key; statusArgs = args; Raise(nameof(Status)); Raise(nameof(StatusKind)); }
    public void RefreshLanguage() { Raise(nameof(Details)); Raise(nameof(Sizes)); Raise(nameof(Mode)); Raise(nameof(ModeCaption)); Raise(nameof(Last)); Raise(nameof(Status)); }
}

