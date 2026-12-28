using System.Diagnostics;
using Sinh.Settings;
using Sinh.Core;

namespace Sinh.App;

internal static class LinuxDesktop
{
    internal static string ConfigHome => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
    internal static string StartupFile => Path.Combine(ConfigHome, "autostart", "sithi.desktop");
    internal static async Task SetStartup(bool enabled)
    {
        if (!enabled) { if (File.Exists(StartupFile)) File.Delete(StartupFile); return; }
        var executable = Environment.ProcessPath ?? throw new IOException("Не найден файл SITHI.");
        static string Arg(string raw)
        {
            if (raw.Any(char.IsControl)) throw new IOException("Недопустимый путь к приложению.");
            return "\"" + raw.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"").Replace("%","%%")
                .Replace("$","\\\\$").Replace("`","\\\\`") + "\"";
        }
        // The bare store apphost lacks its wrapper's libraries. Prefer the installed
        // profile command so that autostart also follows NixOS generations.
        var command = Arg(StartupExecutable(executable, Environment.GetEnvironmentVariable("SITHI_NIX_LAUNCHER"),
            Environment.GetEnvironmentVariable("PATH")));
        if (Path.GetFileName(executable) == "dotnet") command += " " + Arg(typeof(App).Assembly.Location);
        Directory.CreateDirectory(Path.GetDirectoryName(StartupFile)!);
        var temp = StartupFile + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, $"[Desktop Entry]\nType=Application\nName=SITHI\nExec={command} --autostart\nTerminal=false\n");
            File.Move(temp, StartupFile, true);
        }
        finally { File.Delete(temp); }
    }

    internal static string StartupExecutable(string executable, string? wrapper, string? search)
    {
        if (!executable.StartsWith("/nix/store/", StringComparison.Ordinal) ||
            !executable.EndsWith("/lib/sithi/SITHI", StringComparison.Ordinal) ||
            wrapper != executable[..^"/lib/sithi/SITHI".Length] + "/bin/sithi") return executable;
        foreach (var dir in (search ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathFullyQualified(dir)) continue;
            var entry = new FileInfo(Path.Combine(dir, "sithi"));
            try
            {
                if (entry.Exists) return entry.FullName == wrapper || entry.ResolveLinkTarget(true)?.FullName == wrapper
                    ? "sithi" : wrapper;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return wrapper; }
        }
        return wrapper;
    }

    internal static async Task Run(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException(executable);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { process.Kill(true); throw new IOException("Время ожидания истекло."); }
        await output;
        var details = await error;
        if (process.ExitCode != 0) throw new IOException(details.Trim());
    }

    internal static async Task Notify(string title, string body)
    {
        try
        {
            await Run("dbus-send","--session","--print-reply","--dest=org.freedesktop.Notifications",
                "/org/freedesktop/Notifications","org.freedesktop.Notifications.Notify","string:SITHI","uint32:0",
                "string:folder-sync", "string:" + title,"string:" + System.Security.SecurityElement.Escape(body),
                "array:string:", "dict:string:variant:", "int32:5000");
        }
        catch (Exception ex) { Console.Error.WriteLine("SITHI: " + ex.Message); }
    }
}

internal static class SafeEject
{
    internal static Guid? VolumeOf(FolderPair pair) => pair.UsbSide == UsbSide.Source
        ? LinuxVolumes.IsMedia(pair.Source) ? pair.SourceVolumeId : null
        : LinuxVolumes.IsMedia(pair.Destination) ? pair.UsbId : null;
    internal static LinuxVolumes.Mount[] ConnectedTargets(IEnumerable<FolderPair> pairs)
    {
        var map = LinuxVolumes.Mounts();
        var ids = pairs.Select(VolumeOf).ToHashSet();
        return map.ByNumber.Values.Where(m => m.Portable && map.ContainsKey(m.Id) && ids.Contains(m.Id)).ToArray();
    }
    internal static async Task<bool> Eject(LinuxVolumes.Mount expected)
    {
        var current = LinuxVolumes.Mounts();
        if (!current.ByNumber.TryGetValue(expected.Number, out var actual) || actual != expected ||
            !actual.Portable || !current.ContainsKey(actual.Id) || LinuxVolumes.MountNumber(actual.Root) != actual.Number ||
            current.ByNumber.Values.Any(m => m.Device == actual.Device && m.Number != actual.Number))
            throw new IOException("Носитель недоступен или изменился.");
        await LinuxDesktop.Run("gio", "mount", "--eject", actual.Root);
        return !LinuxVolumes.Mounts().ByNumber.Values.Any(m => m.Id == expected.Id);
    }
}
