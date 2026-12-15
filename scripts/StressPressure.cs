using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

public sealed class StressPressure : IDisposable
{
    private const int MiB = 1048576;
    private readonly CancellationTokenSource stop = new();
    private readonly byte[][] memory;
    private readonly Task[] workers;
    private long diskRead;
    private long diskWritten;

    public long DiskReadBytes => Interlocked.Read(ref diskRead);
    public long DiskWrittenBytes => Interlocked.Read(ref diskWritten);
    public long ReservedBytes => (long)memory.Length * 16 * MiB;

    public StressPressure(string folder, int cpuWorkers, int memoryMiB)
    {
        memory = new byte[memoryMiB / 16][];
        for (var index = 0; index < memory.Length; index++)
        {
            var block = memory[index] = new byte[16 * MiB];
            RandomNumberGenerator.Fill(block);
        }

        workers = new Task[cpuWorkers + 3];
        for (var index = 0; index < cpuWorkers; index++)
            workers[index] = Start(BurnCpu);
        for (var index = 0; index < 2; index++)
        {
            var file = Path.Combine(folder, $"pressure-{index}.bin");
            workers[cpuWorkers + index] = Start(() => ExerciseDisk(file));
        }
        workers[^1] = Start(TouchMemory);
    }

    public void VerifyWorkers()
    {
        foreach (var worker in workers)
            if (worker.IsCompleted) throw new InvalidOperationException("A pressure worker ended early.", worker.Exception);
    }

    private static Task Start(Action action) => Task.Factory.StartNew(() =>
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        action();
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void BurnCpu()
    {
        var buffer = RandomNumberGenerator.GetBytes(MiB);
        var digest = new byte[32];
        while (!stop.IsCancellationRequested)
        {
            SHA256.HashData(buffer, digest);
            buffer[digest[0]] ^= digest[1];
        }
    }

    private void TouchMemory()
    {
        while (!stop.IsCancellationRequested)
        {
            foreach (var block in memory)
                for (var offset = 0; offset < block.Length; offset += 4096) block[offset]++;
            stop.Token.WaitHandle.WaitOne(3000);
        }
    }

    private void ExerciseDisk(string path)
    {
        var buffer = RandomNumberGenerator.GetBytes(MiB);
        using var disk = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);
        while (!stop.IsCancellationRequested)
        {
            disk.Position = 0;
            var pass = Stopwatch.StartNew();
            for (var index = 0; index < 96 && !stop.IsCancellationRequested; index++)
            {
                buffer[0]++;
                disk.Write(buffer);
                disk.Flush(true);
                Interlocked.Add(ref diskWritten, buffer.Length);
                if (index % 4 == 0)
                {
                    disk.Seek(-buffer.Length, SeekOrigin.Current);
                    disk.ReadExactly(buffer);
                    Interlocked.Add(ref diskRead, buffer.Length);
                }
                // Leave disk bandwidth for runner telemetry while still forcing sustained flushes.
                var ahead = (index + 1) * 31 - (int)pass.ElapsedMilliseconds;
                if (ahead > 0) stop.Token.WaitHandle.WaitOne(ahead);
            }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { Task.WaitAll(workers); }
        finally { stop.Dispose(); }
    }
}
