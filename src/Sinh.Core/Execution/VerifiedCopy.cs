using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Sinh.Core;

internal static class VerifiedCopy
{
    public static async Task CopyAsync(string source, string target, Entry expected, int speedLimitMiB, IProgress<SyncProgress>? progress, string stage, CancellationToken token, Func<Task>? created = null)
    {
        PathRules.RejectLinks(source);
        await using var input = SharedFile.Open(source);
        var before = SharedFile.Version(input);
        await ToFileAsync(input, target, expected, source, speedLimitMiB, progress, stage, token, created).ConfigureAwait(false);
        SharedFile.VerifyVersion(source, input, before);
    }

    internal static async Task ToFileAsync(Stream input, string target, Entry expected, string inputName, int speedLimitMiB,
        IProgress<SyncProgress>? progress, string stage, CancellationToken token, Func<Task>? created)
    {
        PathRules.RejectLinks(target);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
        if (created != null) await created().ConfigureAwait(false);
        await TransferAsync(input, output, expected, inputName, speedLimitMiB, progress, stage, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        output.Flush(true);
    }

    internal static async Task TransferAsync(Stream input, Stream output, Entry expected, string inputName, int speedLimitMiB,
        IProgress<SyncProgress>? progress, string stage, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(expected.Length, 4096, 131072));
        var watch = Stopwatch.StartNew();
        long copied = 0, lastReport = 0;
        try
        {
            while (true)
            {
                int read;
                try { read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false); }
                catch (IOException ex) when (SharedFile.IsLocked(ex)) { throw SharedFile.Locked(inputName, ex); }
                if (read == 0) break;
                if (read > expected.Length - copied) throw SharedFile.Changed(inputName);
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                copied += read;
                if (watch.ElapsedMilliseconds - lastReport > 100)
                {
                    progress?.Report(new(stage, expected.RelativePath, copied, expected.Length));
                    lastReport = watch.ElapsedMilliseconds;
                }
                if (speedLimitMiB > 0)
                {
                    var delay = (long)(copied * 1000d / (speedLimitMiB * 1048576d)) - watch.ElapsedMilliseconds;
                    if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), token).ConfigureAwait(false);
                }
            }
            if (copied != expected.Length || Convert.ToHexString(hash.GetHashAndReset()) != expected.Hash) throw SharedFile.Changed(inputName);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
