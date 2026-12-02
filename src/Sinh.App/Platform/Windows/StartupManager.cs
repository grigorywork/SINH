using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Sinh.App;

internal static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "SINH";
    private static string AgentFolder => Path.Combine(App.DataDirectory, "Agent");

    internal static async Task UpgradeLegacyAsync()
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "SITHI.deps.json"))) return;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        var oldCommand = "\"" + Path.Combine(AgentFolder, "SINH.exe") + "\" --startup";
        if (string.Equals(key?.GetValue(RunValue) as string, oldCommand, StringComparison.OrdinalIgnoreCase))
            await SetEnabledAsync(true).ConfigureAwait(false);
    }

    internal static async Task<string?> SetEnabledAsync(bool enabled)
    {
        if (!enabled) { using var key = Registry.CurrentUser.OpenSubKey(RunKey, true); key?.DeleteValue(RunValue, false); return null; }
        var source = Environment.ProcessPath ?? throw new IOException("Не найден запущенный EXE.");
        var destination = Path.Combine(AgentFolder, "SITHI.exe");
        if (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "SITHI.deps.json"))) throw new IOException("Помощник устанавливается из portable-сборки, содержащей один SITHI.exe.");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(AgentFolder);
                var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.Copy(source, temporary); File.Move(temporary, destination, true); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }).ConfigureAwait(false);
        }
        using var run = Registry.CurrentUser.CreateSubKey(RunKey, true);
        run.SetValue(RunValue, "\"" + destination + "\" --startup", RegistryValueKind.String);
        return string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ? null : destination;
    }
    internal static void RelaunchLocal(string executable)
    {
        Process.Start(new ProcessStartInfo(executable, "--handoff=" + Environment.ProcessId) { UseShellExecute = true });
        ((App)System.Windows.Application.Current).RequestExit();
    }
}
