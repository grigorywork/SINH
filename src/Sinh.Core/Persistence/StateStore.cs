using System.Text.Json;

namespace Sinh.Core;

public sealed class StateStore(string directory)
{
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public async Task<ConfirmedState?> LoadAsync(Guid pairId, CancellationToken token = default)
    {
        var path = StatePath(pairId);
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<ConfirmedState>(stream, Json, token).ConfigureAwait(false);
        }
        catch (JsonException ex) { throw new IOException("База сравнения повреждена. Автоматическая синхронизация остановлена: " + path, ex); }
    }
    public Task SaveAsync(Guid pairId, ConfirmedState state, CancellationToken token = default) => AtomicJsonAsync(StatePath(pairId), state, token);
    internal FileStream OpenPairLease(Guid pairId)
    {
        var folder = Path.Combine(DirectoryPath, "locks");
        Directory.CreateDirectory(folder);
        return new FileStream(Path.Combine(folder, pairId.ToString("N") + ".lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public Task<TransferReport?> LoadTransferAsync(Guid pairId, CancellationToken token = default) =>
        LoadOptionalAsync<TransferReport>(RunPath("transfers", pairId), token);

    public Task SaveTransferAsync(Guid pairId, TransferReport report, CancellationToken token = default) =>
        report.Files.Count == 0 ? Task.CompletedTask : AtomicJsonAsync(RunPath("transfers", pairId), report, token);

    public Task<MirrorRun?> LoadMirrorAsync(Guid pairId, CancellationToken token = default) =>
        LoadOptionalAsync<MirrorRun>(RunPath("mirrors", pairId), token);

    public Task SaveMirrorAsync(Guid pairId, MirrorRun report, CancellationToken token = default) =>
        AtomicJsonAsync(RunPath("mirrors", pairId), report, token);

    private static async Task<T?> LoadOptionalAsync<T>(string path, CancellationToken token) where T : class
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, token).ConfigureAwait(false);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException ex) { throw new IOException("Отчёт запуска повреждён.", ex); }
    }

    private string RunPath(string folder, Guid id) => Path.Combine(DirectoryPath, folder, id.ToString("N") + ".json");
    private string StatePath(Guid id) => Path.Combine(DirectoryPath, "state", id.ToString("N") + ".json");
    internal static async Task AtomicJsonAsync<T>(string path, T value, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, value, Json, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                // Flush both the stream and OS buffers before publishing the complete snapshot.
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
