using System.Windows;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

internal static class DesktopUi
{
    private static Window Owner => System.Windows.Application.Current.MainWindow;
    private static App Current => (App)System.Windows.Application.Current;
    internal static void Post(Action action) => Current.Dispatcher.InvokeAsync(action);
    internal static void Error(Exception error) => MessageBox.Show(error.Message, "SITHI");
    internal static Task Copy(string text) { System.Windows.Clipboard.SetText(text); return Task.CompletedTask; }
    internal static void ShowMain() => Current.ShowMain();
    internal static void Notify(string title, string body, string kind) => Current.Notify(title, body, kind);
    internal static Task Edit(SettingsStore store, FolderPair? pair) => FolderPairEditor.EditAsync(Owner, store, pair);
    internal static Task Remove(SettingsStore store, FolderPair pair) => FolderPairRemoval.RemoveAsync(Owner, store, pair);
    internal static Task Settings(SettingsStore store, Func<bool> canEdit) =>
        Modal(new SettingsWindow(store, canEdit));
    internal static Task History(FolderPair pair, long limit, MirrorRun? run = null) =>
        Modal(new HistoryWindow(pair, limit, run));
    private static Task Modal(Window window) { window.Owner = Owner; window.ShowDialog(); return Task.CompletedTask; }
    internal static Task<IReadOnlyList<string>?> Types(IReadOnlyList<string> current)
    {
        var dialog = new FileTypesWindow(current) { Owner = Owner };
        return Task.FromResult<IReadOnlyList<string>?>(dialog.ShowDialog() == true ? dialog.Selection : null);
    }
    internal static Task<bool> Plan(SyncPlan plan, bool apply, string a, string b, IReadOnlyList<SpaceEstimate> space, CancellationToken token) =>
        Task.FromResult(CancelableDialog.Show(new PlanWindow(plan, apply, a, b, space), Owner, token) == true);
    internal static Task<bool?> Direction(string a, string b, UsbSide? side, CancellationToken token)
    {
        var dialog = new DirectionWindow(a, b, side);
        return Task.FromResult<bool?>(CancelableDialog.Show(dialog, Owner, token) == true ? dialog.UseDestination : null);
    }
}
