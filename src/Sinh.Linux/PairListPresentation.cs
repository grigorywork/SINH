using Sinh.Settings;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Sinh.App;

/// <summary>Project group headers into a flat, virtualized list. No disk access.</summary>
public sealed class PairListPresentation(ObservableCollection<PairViewModel> rows, Action<FolderGroup> collapsed) : Observable, IDisposable
{
    private readonly HashSet<PairViewModel> tracked = [];
    private readonly Dictionary<string,FolderGroup> groups = [];
    public bool Compact { get; private set; }
    public bool Grouped { get; private set; }
    public bool Mini { get; private set; }
    public string Caption => T(Mini ? "Вид: мини" : Compact ? "Вид: компактный" : "Вид: подробный");
    internal event Action? Changed;
    internal void Configure(AppSettings settings)
    {
        if ((Compact,Grouped,Mini) == (settings.CompactPairs,settings.GroupPairs,settings.MiniPairs)) return;
        (Compact,Grouped,Mini) = (settings.CompactPairs,settings.GroupPairs,settings.MiniPairs);
        Changed?.Invoke();
    }
    internal void Rebuild()
    {
        var current = rows.ToHashSet();
        foreach (var row in tracked.Except(current).ToArray()) { row.PropertyChanged -= RowChanged; tracked.Remove(row); }
        foreach (var row in rows) if (tracked.Add(row)) row.PropertyChanged += RowChanged;
        var used = new HashSet<string>();
        foreach (var group in rows.GroupBy(r => FolderGrouping.Describe(r.Pair).Key))
        {
            var members = group.ToArray();
            var key = members.Length > 1 ? group.Key : "pair:" + members[0].Pair.Id;
            if (!groups.TryGetValue(key,out var header)) groups[key] = header = new(key,members.Length>1,collapsed) { Expanded = true };
            used.Add(key); header.Update(members);
            foreach (var row in members) row.SetGroup(header);
        }
        foreach (var key in groups.Keys.Except(used).ToArray()) groups.Remove(key);
        Changed?.Invoke();
    }
    internal object[] Items()
    {
        if (!Grouped) return rows.Cast<object>().ToArray();
        var result = new List<object>();
        foreach (var cohort in rows.GroupBy(p => p.FolderGroup))
        {
            if (cohort.Key.IsGroup) result.Add(cohort.Key);
            if (!cohort.Key.IsGroup || cohort.Key.Expanded) result.AddRange(cohort);
        }
        return result.ToArray();
    }
    private void RowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not PairViewModel row) return;
        if (args.PropertyName == nameof(row.GroupPath)) Rebuild();
        if (args.PropertyName is nameof(row.Status) or nameof(row.Included)) row.FolderGroup.Refresh();
    }
    internal void RefreshLanguage() { foreach(var group in groups.Values) group.Refresh(); Changed?.Invoke(); }
    public void Dispose() { foreach(var row in tracked) row.PropertyChanged -= RowChanged; tracked.Clear(); }
}
