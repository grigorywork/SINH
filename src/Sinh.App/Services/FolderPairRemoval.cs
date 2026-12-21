using System.Windows;
using Sinh.Settings;

namespace Sinh.App;

internal static class FolderPairRemoval
{
    internal static async Task RemoveAsync(Window owner, SettingsStore store, FolderPair pair)
    {
        var message = Localizer.Format("RemoveProfile", pair.Name, pair.Source, pair.Destination);
        if (MessageBox.Show(owner, message, "SITHI", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        await RemoveConfirmedAsync(store, pair.Id);
    }
    internal static Task RemoveConfirmedAsync(SettingsStore store, Guid id) => store.RemovePairsAsync([id]);
}
