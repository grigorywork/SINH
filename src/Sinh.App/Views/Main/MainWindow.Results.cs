using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MaterialDesignThemes.Wpf;

namespace Sinh.App;

public partial class MainWindow
{
    private void BackToPairs(object sender, RoutedEventArgs e)
    {
        ((MainViewModel)DataContext).DismissResult();
        SyncAction.Focus();
    }

    private static ContextMenu MenuFor(Button button) =>
        new() { PlacementTarget = button, Placement = PlacementMode.Bottom };

    private void ShowTransferMenu(object sender, RoutedEventArgs e)
    {
        var model = (MainViewModel)DataContext;
        var menu = MenuFor((Button)sender);
        var copy = new MenuItem
        {
            Header = Localizer.T("Скопировать список передачи"),
            Icon = ActionContent.Icon(PackIconKind.ClipboardTextOutline),
            IsEnabled = model.Receipts.Count > 0
        };
        copy.Command = new AsyncCommand(async () =>
        {
            if (!model.HasResult) return;
            var receipts = model.Receipts.ToArray();
            var text = await Task.Run(() => FormatBatchAsync(receipts, coordinator.LoadTransferAsync));
            if (!model.HasResult || !receipts.SequenceEqual(model.Receipts)) return;
            if (text == null) { model.SetStatus("Списка передачи пока нет."); return; }
            Clipboard.SetText(text);
            model.SetStatus("Список передачи скопирован.");
        });
        menu.Items.Add(copy);
        menu.IsOpen = true;
    }

    internal static async Task<string?> FormatBatchAsync(IReadOnlyList<MainViewModel.Receipt> receipts,
        Func<Guid, Task<Sinh.Core.TransferReport?>> load)
    {
        if (receipts.Count == 0) return null;
        var result = new System.Text.StringBuilder();
        foreach (var receipt in receipts)
        {
            var report = await load(receipt.PairId);
            if (report == null || report.CompletedAt != receipt.CompletedAt) return null;
            if (result.Length > 0) result.AppendLine().AppendLine();
            result.Append(FormatTransfer(receipt.Name, report));
        }
        return result.ToString();
    }

    // Only probe hardware on explicit demand. Never eject a drive based on its displayed letter.
    private async void ShowEjectMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var model = (MainViewModel)DataContext;
        if (!model.CanEject) return;
        var menu = MenuFor(button);
        menu.Items.Add(new MenuItem { Header = Localizer.T("Проверяем USB-носители…"), IsEnabled = false });
        menu.IsOpen = true;
        var pairs = model.Store.Current.Pairs;
        try
        {
            var targets = await Task.Run(() => SafeEject.ConnectedTargets(pairs));
            if (!menu.IsOpen || !button.IsVisible || !model.CanEject) { menu.IsOpen = false; return; }
            menu.Items.Clear();
            if (targets.Length == 0)
                menu.Items.Add(new MenuItem { Header = Localizer.T("Нет подключённых USB-носителей из настроенных пар."), IsEnabled = false });
            foreach (var target in targets)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = Localizer.T("Извлечь") + " " + target.Drive,
                    Icon = ActionContent.Icon(PackIconKind.Eject),
                    Command = new AsyncCommand(async () =>
                    {
                        if (model.CanEject && model.Store.Current.Pairs.Any(p => SafeEject.VolumeOf(p) == target.Volume))
                            await EjectUsbAsync(() => target);
                    })
                });
            }
        }
        catch (Exception ex) { menu.IsOpen = false; model.SetError(ex); }
    }
}
