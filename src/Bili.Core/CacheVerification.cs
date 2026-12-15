using System.Buffers;
using System.Security.Cryptography;

namespace Bili.Core;

public sealed partial class CacheQueue
{
    // A completed digest is reusable only while the original, write-excluding
    // handle stays open. Never trust a file name, timestamp or length by itself.
    public sealed class VerifiedFile : IDisposable
    {
        readonly Action release;
        int disposed;
        public string Path { get; }
        internal VerifiedFile(string path, Action release)
        {
            Path = path;
            this.release = release;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) release();
        }
    }

    sealed class Verification(DownloadJob job, FileStream stream) : IDisposable
    {
        public readonly DownloadJob Job = job;
        public readonly CancellationTokenSource Lifetime = new();
        public Task<string?> Digest = null!;
        public int Readers;
        public void Dispose()
        {
            Lifetime.Cancel();
            stream.Dispose();
            Lifetime.Dispose();
        }
    }

    readonly Dictionary<string, Verification> reads = [];
    Verification? prepared;
    volatile bool localPlayback;
    int verifyingFiles;
    int verificationPasses;
    int verificationJoins;
    public int VerificationPasses => Volatile.Read(ref verificationPasses);
    public int VerificationJoins => Volatile.Read(ref verificationJoins);

    // Only one speculative read may wait for a future click. A click consumes
    // the preparation and shares it with any other calls opening the same item.
    public static int VerificationLeadSeconds(long bytes) =>
        (int)Math.Clamp(2 + Math.Ceiling(bytes / (96d * 1024 * 1024)), 12, 40);

    public bool ShouldPrepareEarly(string partKey, double remaining)
    {
        if (!(remaining > 0 && remaining <= 40)) return false;
        lock (sync)
        {
            var job = prepared?.Job.Media.PartKey == partKey ? prepared.Job :
                jobs.Values.FirstOrDefault(j => j.Complete && j.Media.PartKey == partKey);
            if (job == null || !job.Complete) return false;
            int seconds = VerificationLeadSeconds(job.Total);
            return seconds > 12 && remaining <= seconds;
        }
    }

    public void SetLocalPlayback(bool reading) => localPlayback = reading;
    int DiskLimit => Volatile.Read(ref verifyingFiles) > 0 ? 8 : localPlayback ? 24 : 0;
    public int TransferLimitMiBs
    {
        get
        {
            int limit = preferences().LimitMiBs;
            int cap = DiskLimit;
            return cap <= 0 ? limit : limit <= 0 ? cap : Math.Min(cap, limit);
        }
    }

    static FileStream OpenSequential(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
        1, FileOptions.Asynchronous | FileOptions.SequentialScan);

    async Task<string> ReadDigest(FileStream stream, Verification? operation, CancellationToken ct)
    {
        // Read in bounded pooled blocks to avoid thousands of small reads
        // and repeated large-array allocations when switching between files.
        int size = stream.Length >= 64 * 1024 * 1024 ? 1024 * 1024 : 128 * 1024;
        byte[] block = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long mark = Environment.TickCount64, bytes = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int count = await stream.ReadAsync(block.AsMemory(0, size), ct).ConfigureAwait(false);
                if (count == 0) break;
                hash.AppendData(block, 0, count);
                // A post-transfer check yields to the player. A speculative
                // check yields during local playback until a click claims it.
                int cap = operation == null ? DiskLimit :
                    localPlayback && Volatile.Read(ref operation.Readers) == 0 ? 96 : 0;
                bytes += count;
                if (cap > 0)
                {
                    long delay = bytes * 1000 / (cap * 1048576L) - (Environment.TickCount64 - mark);
                    if (delay > 0)
                        await Task.Delay((int)Math.Min(delay, 150), ct).ConfigureAwait(false);
                }
                if (cap <= 0 || Environment.TickCount64 - mark >= 250)
                {
                    mark = Environment.TickCount64;
                    bytes = 0;
                }
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }

    async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = OpenSequential(path);
        return await ReadDigest(stream, null, ct).ConfigureAwait(false);
    }

    Verification BeginRead(DownloadJob job)
    {
        var stream = OpenSequential(PathOf(job));
        if (stream.Length != job.Total)
        {
            stream.Dispose();
            throw new InvalidDataException("缓存文件大小已变化，请重新缓存。");
        }
        var operation = new Verification(job, stream);
        reads.Add(job.Id, operation);
        var token = operation.Lifetime.Token;
        Interlocked.Increment(ref verificationPasses);
        Interlocked.Increment(ref verifyingFiles);
        operation.Digest = Task.Run(async () =>
        {
            try { return await ReadDigest(stream, operation, token).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                return null;
            }
            finally { Interlocked.Decrement(ref verifyingFiles); }
        });
        return operation;
    }

    void DropRead(Verification operation)
    {
        if (reads.GetValueOrDefault(operation.Job.Id) != operation) return;
        reads.Remove(operation.Job.Id);
        operation.Dispose();
    }

    void ReleaseRead(Verification operation)
    {
        lock (sync)
        {
            if (--operation.Readers == 0) DropRead(operation);
        }
    }

    public void ForgetPrepared()
    {
        lock (sync)
        {
            if (prepared == null) return;
            DropRead(prepared);
            prepared = null;
        }
    }

    public void Prepare(DownloadJob job, double expectedWait = 0)
    {
        lock (sync)
        {
            if (shutdown.IsCancellationRequested || !job.Complete || jobs.GetValueOrDefault(job.Id) != job ||
                reads.ContainsKey(job.Id)) return;
            ForgetPrepared();
            try
            {
                prepared = BeginRead(job);
                int ahead = double.IsFinite(expectedWait) ? (int)Math.Clamp(Math.Ceiling(expectedWait), 0, 40) : 0;
                int hold = Math.Max(ahead, VerificationLeadSeconds(job.Total)) + 3;
                _ = ExpireAsync(prepared, hold, prepared.Lifetime.Token);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
    }

    async Task ExpireAsync(Verification operation, int lifetime, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(lifetime), token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        lock (sync)
        {
            if (prepared == operation) ForgetPrepared();
        }
    }

    void MarkMissing(DownloadJob job, string reason)
    {
        var missing = job with { State = JobState.Missing, Note = reason };
        lock (sync)
        {
            if (shutdown.IsCancellationRequested || jobs.GetValueOrDefault(job.Id) != job) return;
            SaveLocked(missing);
        }
        Signal(missing);
    }

    Verification Claim(DownloadJob job, CancellationToken ct)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(shutdown.IsCancellationRequested, this);
            if (!job.Complete || jobs.GetValueOrDefault(job.Id) != job)
                throw new InvalidOperationException("此缓存未完成、已更改或已过期。");
            if (prepared?.Job != job) ForgetPrepared();
            if (reads.TryGetValue(job.Id, out var operation))
            {
                if (operation.Job != job) throw new IOException("缓存文件正在被使用。");
                if (operation == prepared) prepared = null;
                Interlocked.Increment(ref verificationJoins);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                operation = BeginRead(job);
            }
            operation.Readers++;
            return operation;
        }
    }

    public async Task<VerifiedFile> OpenVerifiedAsync(DownloadJob job, CancellationToken ct)
    {
        Verification operation;
        try { operation = Claim(job, ct); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        {
            MarkMissing(job, "找不到完整的缓存文件。");
            throw new IOException("缓存文件缺失，请重新缓存。", ex);
        }
        try
        {
            var digest = await operation.Digest.WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (digest == null) throw new IOException("无法校验缓存文件，请重试。");
            if (job.Digest != digest)
            {
                MarkMissing(job, "完整性校验失败，请重新缓存。");
                throw new InvalidDataException("缓存文件内容已变化，不能播放。");
            }
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(shutdown.IsCancellationRequested, this);
                if (job.Expired || jobs.GetValueOrDefault(job.Id) != job)
                    throw new InvalidOperationException("此缓存已更改或已过期。");
            }
            return new VerifiedFile(PathOf(job), () => ReleaseRead(operation));
        }
        catch
        {
            ReleaseRead(operation);
            throw;
        }
    }

    public async Task<string> OpenAsync(DownloadJob job, CancellationToken ct)
    {
        using var file = await OpenVerifiedAsync(job, ct).ConfigureAwait(false);
        return file.Path;
    }

    async Task FinishReadsAsync()
    {
        Task[] pendingReads;
        lock (sync)
        {
            prepared = null;
            pendingReads = reads.Values.Select(op => (Task)op.Digest).ToArray();
            foreach (var operation in reads.Values) operation.Dispose();
            reads.Clear();
        }
        await Task.WhenAll(pendingReads).ConfigureAwait(false);
    }
}
