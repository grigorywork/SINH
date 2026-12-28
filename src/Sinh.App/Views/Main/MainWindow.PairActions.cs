using System.Text;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

public partial class MainWindow
{
    internal void AddPairActions(ContextMenu menu, PairViewModel row)
    {
        var model = (MainViewModel)DataContext;
        void Add(string caption, PackIconKind kind, Func<Task> action, Func<bool>? allowed = null)
        {
            var item = new MenuItem
            {
                Header = Localizer.T(caption),
                Icon = new PackIcon { Kind = kind, Width = 18, Height = 18 },
                Command = new AsyncCommand(action, allowed)
            };
            menu.Items.Add(item);
        }

        Add("Типы файлов…", row.Pair.IncludedExtensions.Count == 0 ? PackIconKind.FilterOutline : PackIconKind.Filter, () => model.EditFileTypesAsync(row), () => model.CanEditPairOptions);
        Add("Скопировать список передачи", PackIconKind.ClipboardTextOutline, async () =>
        {
            var report = await coordinator.LoadTransferAsync(row.Pair.Id);
            if (report is not { Files.Count: > 0 })
            {
                model.SetStatus("Списка передачи пока нет.");
                return;
            }
            Clipboard.SetText(FormatTransfer(row.Name, report));
            model.SetStatus("Список передачи скопирован.");
        });
        menu.Items.Add(new Separator());
        Add("Сравнить и проверить место", PackIconKind.Harddisk, async () =>
        {
            if (model.CanEditPairOptions && model.RunPair is { } run) await run(row, false);
        }, () => model.CanEditPairOptions);
        Add("Восстановление после зеркала", PackIconKind.History, async () =>
        {
            var mirror = await coordinator.LoadMirrorAsync(row.Pair.Id);
            if (mirror == null) model.SetStatus("Запуска зеркала для восстановления пока нет.");
            else await model.OpenMirrorHistory(row, mirror);
        }, () => model.CanEditPairOptions);
        Add("Безопасно извлечь USB", PackIconKind.Eject, () => EjectUsbAsync(() => SafeEject.Resolve(row.Pair)),
            () => model.CanEditPairOptions && SafeEject.VolumeOf(row.Pair) != null);
    }

    internal Task EjectUsbAsync(Func<SafeEject.Target> resolve, Action<string>? notify = null)
    {
        var model = (MainViewModel)DataContext;
        return model.RunPairOptionAsync(async () =>
        {
            var target = await Task.Run(resolve);
            var drives = await Task.Run(() => SafeEject.DriveRoots(target));
            var ejected = await scheduler.EjectWithWatchersReleasedAsync(drives, () => Task.Run(() => SafeEject.EjectAsync(target)));
            var message = ejected ? "Носитель можно безопасно извлечь." : "Windows приняла запрос. Дождитесь подтверждения извлечения.";
            model.SetStatus(message);
            notify?.Invoke(Localizer.T(message));
        });
    }
}
