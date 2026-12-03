using System.IO;
using System.Windows;
using Sinh.Settings;
using Forms = System.Windows.Forms;

namespace Sinh.App;

internal sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon tray = new() { Text = "SITHI · MSS9LN", Visible = false };
    private readonly SettingsStore store;
    internal TrayService(SettingsStore store)
    {
        this.store = store;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть SITHI", null, (_, _) => ((App)System.Windows.Application.Current).ShowMain());
        menu.Items.Add("Пауза всех пар", null, async (_, _) =>
        {
            try { await store.UpdateAsync(s => s with { Pairs = s.Pairs.Select(p => p with { Paused = true }).ToArray() }); }
            catch (Exception ex) { Notify("Ошибка", ex.Message, "error"); }
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ((App)System.Windows.Application.Current).RequestExit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ((App)System.Windows.Application.Current).ShowMain();
        store.Changed += SettingsChanged; ApplyIcon(); tray.Visible = true;
    }
    private void SettingsChanged(object? sender, AppSettings e) => System.Windows.Application.Current.Dispatcher.InvokeAsync(ApplyIcon);
    private void ApplyIcon()
    {
        var menu = tray.ContextMenuStrip;
        if (menu != null) { menu.Items[0].Text = Localizer.T("Открыть SITHI"); menu.Items[1].Text = Localizer.T("Пауза всех пар"); menu.Items[3].Text = Localizer.T("Выход"); }
        if (tray.Icon != null) return;
        var resource = System.Windows.Application.GetResourceStream(AssetUris.For("Assets/mirror.ico"));
        using var stream = resource!.Stream;
        var previous = tray.Icon; tray.Icon = new System.Drawing.Icon(stream); previous?.Dispose();
    }
    internal void Notify(string title, string message, string kind)
    {
        var s = store.Current;
        if (kind == "success" && !s.NotifySuccess || kind is ("error" or "warning") && !s.NotifyError || kind == "conflict" && !s.NotifyConflict) return;
        tray.ShowBalloonTip(5000, "SITHI · " + Localizer.T(title), message.Length > 240 ? message[..240] : message, kind == "error" ? Forms.ToolTipIcon.Error : kind is "conflict" or "warning" ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }
    public void Dispose() { store.Changed -= SettingsChanged; tray.Visible = false; var icon = tray.Icon; var menu = tray.ContextMenuStrip; tray.Dispose(); icon?.Dispose(); menu?.Dispose(); }
}
