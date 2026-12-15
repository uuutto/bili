using System.Buffers.Binary;

namespace Bili.Core;

public sealed record CoverFile(byte[] Bytes, string Extension)
{
    public static CoverFile Validate(byte[] data)
    {
        if (data.Length < 32)
            throw new InvalidDataException("图片数据不完整。");
        var b = data.AsSpan();
        if (b.StartsWith(new byte[] { 255, 216, 255 }) && b.LastIndexOf(new byte[] { 255, 217 }) > 0)
            return new(data, ".jpg");
        if (b.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) && b[12..].StartsWith("IHDR"u8) && b.LastIndexOf("IEND"u8) > 0)
            return new(data, ".png");
        if (b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8) && BinaryPrimitives.ReadUInt32LittleEndian(b[4..]) + 8L <= b.Length)
            return new(data, ".webp");
        if (b.StartsWith("GIF89a"u8) || b.StartsWith("GIF87a"u8))
            return new(data, ".gif");
        throw new InvalidDataException("来源未返回可用图片，封面没有保存。");
    }
    public async Task<string> SaveUniqueAsync(string directory, string stem, CancellationToken token = default)
    {
        Directory.CreateDirectory(directory);
        var name = Display.SafeName(stem);
        for (int i = 1; i <= 1000; i++)
        {
            var file = Path.Combine(directory, (i == 1 ? name : $"{name} ({i})") + Extension);
            if (File.Exists(file))
                continue;
            try
            {
                await WriteNewAsync(file, token).ConfigureAwait(false);
                return file;
            }
            catch (IOException) when (File.Exists(file)) { }
        }
        throw new IOException("同名文件太多，请换一个名称。");
    }
    public async Task WriteNewAsync(string destination, CancellationToken token = default)
    {
        if (!string.Equals(Path.GetExtension(destination), Extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"请使用原始图片扩展名 {Extension}。");
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".bili-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await output.WriteAsync(Bytes, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed class CoverService(HttpClient http, string directory)
{
    readonly SemaphoreSlim slots = new(5);
    readonly SemaphoreSlim diskReads = new(4);
    sealed class Transfer
    {
        public readonly CancellationTokenSource Cancel = new();
        public required Task<byte[]?> Result;
        public int Readers;
    }
    readonly Lock gate = new();
    readonly Dictionary<string, Transfer> pending = new(StringComparer.Ordinal);
    long joined, hits, reads;
    public long Joined => Interlocked.Read(ref joined);
    public long Hits => Interlocked.Read(ref hits);
    public long Reads => Interlocked.Read(ref reads);
    // One deadline for all network misses. Replacing the window wakes its
    // readers so that they follow the new click instead of the old timeout.
    sealed class PlaybackWindow
    {
        readonly Timer deadline;
        readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ready => released.Task;
        public PlaybackWindow()
        {
            deadline = new Timer(_ => Release());
            deadline.Change(5000, Timeout.Infinite);
        }
        public void Release()
        {
            deadline.Dispose();
            released.TrySetResult();
        }
    }
    PlaybackWindow? priority;
    public void PrioritizePlayback(bool active) =>
        Interlocked.Exchange(ref priority, active ? new PlaybackWindow() : null)?.Release();

    const int Maximum = 24 * 1024 * 1024;
    public async Task<CoverFile> OriginalAsync(string address, CancellationToken ct)
    {
        if (!Address.IsImageUrl(address, out var url))
            throw new InvalidDataException("没有可保存的封面。");
        using var req = Catalog.Request(url);
        using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"读取封面失败（{(int)response.StatusCode}）。");
        if (response.Content.Headers.ContentLength > Maximum)
            throw new IOException("封面文件超过 24 MB。");
        await response.Content.LoadIntoBufferAsync(Maximum, ct).ConfigureAwait(false);
        return CoverFile.Validate(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
    }
    public string CachePath(string url) => Path.Combine(directory, Address.Hash(url) + ".thumb");
    public async Task<byte[]?> TryReadPreviewAsync(string address, CancellationToken ct)
    {
        if (!Address.IsImageUrl(address, out var url))
            return null;
        var path = CachePath(url.AbsoluteUri);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is <= 32 or > Maximum)
            return null;
        try
        {
            return CoverFile.Validate(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)).Bytes;
        }
        catch (InvalidDataException) { File.Delete(path); return null; }
        catch (FileNotFoundException) { return null; }
    }
    public async Task<byte[]?> PreviewAsync(string address, CancellationToken ct, bool memoryOnly = false)
    {
        if (!Address.IsImageUrl(address, out var url))
            return null;
        ct.ThrowIfCancellationRequested();
        // Personal previews may belong to different profiles even for an identical URL.
        if (memoryOnly) return await ReadPreview(url, true, ct).ConfigureAwait(false);
        Transfer transfer;
        var key = url.AbsoluteUri;
        lock (gate)
        {
            if (!pending.TryGetValue(key, out transfer!))
            {
                transfer = new Transfer { Result = Task.FromResult<byte[]?>(null) };
                pending.Add(key, transfer);
                transfer.Result = ReadPreview(url, false, transfer.Cancel.Token);
            }
            else Interlocked.Increment(ref joined);
            transfer.Readers++;
        }
        try { return await transfer.Result.WaitAsync(ct).ConfigureAwait(false); }
        finally
        {
            bool last;
            lock (gate)
            {
                last = --transfer.Readers == 0;
                if (last) pending.Remove(key);
            }
            if (last)
            {
                if (!transfer.Result.IsCompleted) transfer.Cancel.Cancel();
                transfer.Cancel.Dispose();
            }
        }
    }

    async Task<CoverFile> FetchPreview(string address, CancellationToken ct)
    {
        while (Volatile.Read(ref priority) is { Ready.IsCompleted: false } window)
            await window.Ready.WaitAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return await OriginalAsync(address, ct).ConfigureAwait(false);
    }

    async Task<byte[]?> ReadPreview(Uri url, bool memoryOnly, CancellationToken ct)
    {
        string address = url.AbsoluteUri;
        var path = CachePath(address);
        await diskReads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cached = await TryReadPreviewAsync(address, ct).ConfigureAwait(false);
            Interlocked.Increment(ref reads);
            if (cached != null)
            {
                Interlocked.Increment(ref hits);
                return cached;
            }
        }
        finally { diskReads.Release(); }
        // An online miss must never block an unrelated local disk hit.
        await slots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CoverFile image;
            try
            {
                string sized = string.IsNullOrWhiteSpace(url.Query) && !url.AbsolutePath.Contains('@') && url.Host.EndsWith(".hdslb.com", StringComparison.Ordinal)
                    ? url.AbsoluteUri + "@600w_338h_1c.jpg" : url.AbsoluteUri;
                image = await FetchPreview(sized, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or InvalidDataException && !ct.IsCancellationRequested)
            {
                image = await FetchPreview(address, ct).ConfigureAwait(false);
            }
            if (memoryOnly)
                return image.Bytes;
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".partial");
            try
            {
                await File.WriteAllBytesAsync(temp, image.Bytes, ct).ConfigureAwait(false);
                File.Move(temp, path, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { try { File.Delete(temp); } catch (IOException) { } }
            return image.Bytes;
        }
        finally { slots.Release(); }
    }
    public long Trim(long limit = 160L * 1024 * 1024)
    {
        var files = new DirectoryInfo(directory).EnumerateFiles("*.thumb")
            .Where(f => f.Name.Length == 70 && f.Name[..64].All(char.IsAsciiHexDigit)).OrderByDescending(f => f.LastWriteTimeUtc);
        long used = 0, removed = 0;
        foreach (var f in files)
        {
            try
            {
                var size = f.Length;
                if (size + used <= limit)
                {
                    used += size;
                    continue;
                }
                f.Delete();
                removed += size;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }
}
