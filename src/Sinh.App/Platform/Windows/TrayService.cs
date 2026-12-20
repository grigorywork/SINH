using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using Sinh.Settings;
using Forms = System.Windows.Forms;

namespace Sinh.App;

internal sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon tray = new() { Text = "SITHI · MSS9LN", Visible = false };
    private readonly SettingsStore store;
    private readonly MainWindow window;
    private readonly MainViewModel model;
    private readonly Forms.ToolStripMenuItem statusItem = new() { Enabled = false };
    private readonly Forms.ToolStripMenuItem openItem = new();
    private readonly Forms.ToolStripMenuItem pauseItem = new();
    private readonly Forms.ToolStripMenuItem ejectItem = new();
    private readonly Forms.ToolStripMenuItem exitItem = new();
    private readonly Icon idleIcon;
    private readonly Icon busyIcon;
    private readonly Icon writingIcon;
    private bool hasUsb;
    private bool disposed;

    internal TrayService(SettingsStore store, MainWindow window, MainViewModel model)
    {
        this.store = store;
        this.window = window;
        this.model = model;
        using (var stream = System.Windows.Application.GetResourceStream(AssetUris.For("Assets/mirror.ico"))!.Stream)
        using (var icon = new Icon(stream))
            idleIcon = (Icon)icon.Clone();
        busyIcon = BadgedIcon(idleIcon, Color.Gold);
        writingIcon = BadgedIcon(idleIcon, Color.DodgerBlue);
        var menu = new Forms.ContextMenuStrip();
        openItem.Click += (_, _) => ((App)System.Windows.Application.Current).ShowMain();
        pauseItem.Click += async (_, _) =>
        {
            try { await store.UpdateAsync(s => s with { Pairs = s.Pairs.Select(p => p with { Paused = true }).ToArray() }); }
            catch (Exception ex) { Notify("Ошибка", ex.Message, "error"); }
        };
        ejectItem.DropDownItems.Add("");
        ejectItem.DropDownOpening += async (_, _) => await LoadUsbTargetsAsync();
        exitItem.Click += (_, _) => ((App)System.Windows.Application.Current).RequestExit();
        menu.Items.AddRange([statusItem, new Forms.ToolStripSeparator(), openItem, pauseItem, ejectItem, new Forms.ToolStripSeparator(), exitItem]);
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ((App)System.Windows.Application.Current).ShowMain();
        store.Changed += SettingsChanged;
        model.ActivityChanged += ApplyActivity;
        RefreshLabels();
        tray.Visible = true;
    }

    private void SettingsChanged(object? sender, AppSettings e) => System.Windows.Application.Current.Dispatcher.InvokeAsync(RefreshLabels);

    private void RefreshLabels()
    {
        if (disposed) return;
        openItem.Text = Localizer.T("Открыть SITHI");
        pauseItem.Text = Localizer.T("Пауза всех пар");
        ejectItem.Text = Localizer.T("Безопасно извлечь USB");
        exitItem.Text = Localizer.T("Выход");
        hasUsb = store.Current.Pairs.Any(pair => SafeEject.VolumeOf(pair) != null);
        ApplyActivity();
    }

    internal static string ActivityText(MainViewModel model)
    {
        if (model.WritingFiles) return Localizer.Format("TrayWriting", model.PendingFiles, model.PendingPairs);
        if (model.BatchActive) return Localizer.Format("TrayQueue", model.PendingPairs);
        return Localizer.T(model.CanEditPairOptions ? "SITHI в простое" : "SITHI выполняет операцию");
    }

    private void ApplyActivity()
    {
        if (disposed) return;
        var text = ActivityText(model);
        statusItem.Text = text;
        var tip = text.Length > 63 ? text[..63] : text;
        if (tray.Text != tip) tray.Text = tip;
        var icon = model.WritingFiles ? writingIcon : model.CanEditPairOptions ? idleIcon : busyIcon;
        if (tray.Icon != icon) tray.Icon = icon;
        ejectItem.Enabled = model.CanEditPairOptions && hasUsb;
    }

    private async Task LoadUsbTargetsAsync()
    {
        var placeholder = new Forms.ToolStripMenuItem(Localizer.T("Проверяем USB-носители…")) { Enabled = false };
        ClearUsbTargets();
        ejectItem.DropDownItems.Add(placeholder);
        var pairs = store.Current.Pairs;
        try
        {
            var targets = await Task.Run(() => SafeEject.ConnectedTargets(pairs));
            if (disposed || !ejectItem.DropDownItems.Contains(placeholder)) return;
            if (targets.Length == 0) { placeholder.Text = Localizer.T("Нет подключённых USB-носителей из настроенных пар."); return; }
            ClearUsbTargets();
            foreach (var target in targets)
                ejectItem.DropDownItems.Add(target.Drive.TrimEnd('\\'), null, async (_, _) =>
                {
                    if (!model.CanEditPairOptions || !store.Current.Pairs.Any(pair => SafeEject.VolumeOf(pair) == target.Volume)) return;
                    try { await window.EjectUsbAsync(() => target, message => ShowUsbMessage(message, Forms.ToolTipIcon.Info)); }
                    catch (Exception ex) { ShowUsbMessage(Localizer.Error(ex), Forms.ToolTipIcon.Error); }
                });
        }
        catch (Exception ex)
        {
            if (!disposed && ejectItem.DropDownItems.Contains(placeholder)) placeholder.Text = Localizer.Error(ex);
        }
    }

    private void ClearUsbTargets()
    {
        while (ejectItem.DropDownItems.Count > 0)
        {
            var item = ejectItem.DropDownItems[0];
            ejectItem.DropDownItems.RemoveAt(0);
            item.Dispose();
        }
    }

    private void ShowUsbMessage(string message, Forms.ToolTipIcon icon)
    {
        if (!disposed) tray.ShowBalloonTip(5000, "SITHI · USB", message, icon);
    }

    private static Icon BadgedIcon(Icon baseIcon, Color color)
    {
        using var image = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));
        graphics.FillEllipse(Brushes.Black, 18, 18, 14, 14);
        using var badge = new SolidBrush(color);
        graphics.FillEllipse(badge, 20, 20, 10, 10);
        var handle = image.GetHicon();
        try { using var borrowed = Icon.FromHandle(handle); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
    internal void Notify(string title, string message, string kind)
    {
        var s = store.Current;
        if (kind == "success" && !s.NotifySuccess || kind is ("error" or "warning") && !s.NotifyError || kind == "conflict" && !s.NotifyConflict) return;
        tray.ShowBalloonTip(5000, "SITHI · " + Localizer.T(title), message.Length > 240 ? message[..240] : message, kind == "error" ? Forms.ToolTipIcon.Error : kind is "conflict" or "warning" ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }
    public void Dispose()
    {
        disposed = true;
        store.Changed -= SettingsChanged;
        model.ActivityChanged -= ApplyActivity;
        tray.Visible = false;
        var menu = tray.ContextMenuStrip;
        tray.Dispose();
        menu?.Dispose();
        idleIcon.Dispose();
        busyIcon.Dispose();
        writingIcon.Dispose();
    }
}
