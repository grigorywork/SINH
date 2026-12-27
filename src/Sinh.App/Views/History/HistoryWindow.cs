using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

public sealed class HistoryWindow : SithiWindow
{
    private sealed record HistoryRow(HistoryEntry Entry, string OriginalPath)
    {
        public DateTimeOffset CreatedAt => Entry.CreatedAt;
        public Entry Version => Entry.Version;
        public string Kind => Localizer.T(Entry.SafetyCopy ? "Защитная копия переноса" : "Версия истории");
    }
    private readonly DataGrid table = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, EnableRowVirtualization = true };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock usage = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
    private readonly HistoryStore history;
    private readonly FolderPair pair;
    private readonly long limit;
    private readonly MirrorRun? mirror;
    private readonly CancellationTokenSource cancellation = new();
    public HistoryWindow(FolderPair pair, long limit, MirrorRun? mirror = null) : this(pair, limit, new HistoryStore(App.DataDirectory), mirror) { }

    internal HistoryWindow(FolderPair pair, long limit, HistoryStore history, MirrorRun? mirror = null)
    {
        this.history = history;
        this.pair = pair; this.limit = limit; this.mirror = mirror; Title = mirror == null ? "SITHI — история файлов" : Localizer.T("Восстановление после зеркала"); Width = 960; Height = 600; MinWidth = 600; MinHeight = 400; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var grid = new Grid { Margin = new Thickness(24) }; grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); Content = grid;
        status.Text = mirror == null ? Localizer.Format("HistoryIntro", pair.Name) : Localizer.Format("MirrorHistoryIntro", pair.Name, mirror.CompletedAt.ToLocalTime().ToString("g"));
        var heading = new StackPanel();
        heading.Children.Add(status);
        heading.Children.Add(usage);
        grid.Children.Add(heading);
        table.Columns.Add(new DataGridTextColumn { Header = "Дата", Binding = new Binding("CreatedAt") { StringFormat = "g" }, Width = 160 }); table.Columns.Add(new DataGridTextColumn { Header = "Исходный путь", Binding = new Binding("OriginalPath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) }); table.Columns.Add(new DataGridTextColumn { Header = "Байт", Binding = new Binding("Version.Length"), Width = 100 }); Grid.SetRow(table, 1); grid.Children.Add(table);
        table.Columns.Add(new DataGridTextColumn { Header = "Тип", Binding = new Binding("Kind"), Width = 160 });
        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) }; Grid.SetRow(buttons, 2); grid.Children.Add(buttons);
        var restore = new Button { Content = "Восстановить выбранную версию" }; buttons.Children.Add(restore);
        var remove = new Button { Content = "Удалить версию из истории" }; buttons.Children.Add(remove);
        buttons.Children.Add(new Button { Content = "Закрыть", IsCancel = true });
        remove.Click += async (_, _) =>
        {
            if (table.SelectedItem is not HistoryRow row || !restore.IsEnabled) return;
            var selected = row.Entry;
            if (MessageBox.Show(this, Localizer.T("Безвозвратно удалить выбранную архивную версию?") + "\n" + row.OriginalPath,
                "SITHI", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            restore.IsEnabled = remove.IsEnabled = false;
            try { await history.DeleteAsync(selected, cancellation.Token); await LoadAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { status.Text = Localizer.Error(ex); }
            finally { restore.IsEnabled = remove.IsEnabled = true; }
        };
        restore.Click += async (_, _) =>
        {
            if (table.SelectedItem is not HistoryRow row) return;
            var selected = row.Entry;
            restore.IsEnabled = remove.IsEnabled = false;
            try
            {
                var target = await Task.Run(() => HistoryTarget.Resolve(selected, pair));
                if (MessageBox.Show(this, Localizer.T("Восстановить файл?") + "\n" + target.DisplayPath + "\n" + Localizer.T("Текущая версия, если есть, попадёт в историю."),
                    "SITHI", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                await Task.Run(() => history.RestoreAsync(target.Entry, [target.Root], limit, cancellation.Token, target.Available));
                status.Text = Localizer.T("Версия восстановлена. Перед следующей синхронизацией сверка обнаружит это изменение."); await LoadAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { restore.IsEnabled = remove.IsEnabled = true; }
        };
        Loaded += async (_, _) => await LoadAsync(); Closed += (_, _) => cancellation.Cancel();
    }
    private async Task LoadAsync()
    {
        try
        {
            var (rows, capacity) = await Task.Run(async () =>
            {
                var entries = await history.ListAsync(pair.Id, cancellation.Token, mirror?.RunId);
                var mounts = WindowsVolumes.Mounts();
                var a = WindowsVolumes.ResolveSide(pair, false, mounts) ?? pair.Source;
                var b = WindowsVolumes.ResolveSide(pair, true, mounts) ?? pair.Destination;
                var rows = entries.Select(entry => new HistoryRow(entry,
                    entry.RootIdentity != null && entry.RootIdentity == WindowsVolumes.StableSource(pair) ? System.IO.Path.Combine(a, entry.Version.RelativePath)
                    : entry.RootIdentity != null && entry.RootIdentity == WindowsVolumes.StableDestination(pair) ? System.IO.Path.Combine(b, entry.Version.RelativePath)
                    : entry.OriginalPath)).ToArray();
                return (rows, history.GetCapacity(limit, cancellation.Token));
            });
            table.ItemsSource = rows;
            usage.Text = Localizer.Format("HistoryUsage", Localizer.FileSize(capacity.UsedBytes), Localizer.FileSize(capacity.LimitBytes));
            if (capacity.NearLimit) usage.Text += " " + Localizer.T("История близка к лимиту.");
            if (mirror != null && table.Items.Count == 0) status.Text = Localizer.T("Сохранённых версий этого запуска нет.");
            if (history.Warnings.Count > 0) status.Text = Localizer.T("Некоторые записи истории повреждены. Оригиналы сохранены:") + "\n" + string.Join("\n", history.Warnings.Take(3));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { status.Text = Localizer.Error(ex); }
    }
}
