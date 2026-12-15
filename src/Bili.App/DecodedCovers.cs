namespace Bili.Desktop;

internal sealed partial class Shell
{
    // All accesses, including continuations, stay on the shell dispatcher.
    // Offline readers can only share other disk-only requests. Account cards
    // bypass the lookup, memory store and in-flight dictionary altogether.
    readonly record struct CoverKey(string Url, int Width, bool Offline);
    sealed class DecodedCovers
    {
        sealed record Entry(CoverKey Key, BitmapImage Picture, long Bytes);
        readonly LinkedList<Entry> recency = new();
        readonly Dictionary<CoverKey, LinkedListNode<Entry>> lookup = new();
        public long Bytes { get; private set; }
        public long Hits { get; private set; }
        public long Misses { get; private set; }
        public BitmapImage? Find(CoverKey key)
        {
            if (!lookup.TryGetValue(key, out var node))
            {
                Misses++;
                return null;
            }
            recency.Remove(node);
            recency.AddFirst(node);
            Hits++;
            return node.Value.Picture;
        }
        // Count the decoded BGRA surface. Avoid retaining unusually large or
        // animated sources, unknown dimensions, and unbounded tiny entries.
        public static long Cost(int width, int height)
        {
            if (width is <= 0 or > 4096 || height is <= 0 or > 4096) return 0;
            long bytes = 4L * width * height;
            return bytes > 4L * 1024 * 1024 ? 0 : Math.Max(4096, bytes);
        }
        public void Store(CoverKey key, BitmapImage picture, long budget)
        {
            if (budget <= 0 || picture.IsAnimatedBitmap || lookup.ContainsKey(key)) return;
            long cost = Cost(picture.PixelWidth, picture.PixelHeight);
            if (cost == 0 || cost > budget) return;
            var entry = new Entry(key, picture, cost);
            lookup.Add(key, recency.AddFirst(entry));
            Bytes += cost;
            Trim(budget);
        }
        public void Trim(long budget)
        {
            while ((Bytes > budget || lookup.Count > 128) && recency.Last is { } last)
            {
                Bytes -= last.Value.Bytes;
                lookup.Remove(last.Value.Key);
                recency.RemoveLast();
            }
        }
    }
    sealed class DecodeWork
    {
        public readonly CancellationTokenSource Cancel = new();
        public Task<BitmapImage?> Result = null!;
        public int Readers;
        public bool Stored;
    }

    readonly DecodedCovers decodedCovers = new();
    readonly Dictionary<CoverKey, DecodeWork> decoding = new();
    readonly SemaphoreSlim decodeSlots = new(2);
    long joinedDecodes;
    long DecodedBudget => memoryTight || minimized || closing ? 0 :
        suspendedFeed ? (prefs.Performance == PerformanceMode.Economy ? 1L : 3L) * 1024 * 1024 :
        (prefs.Performance switch { PerformanceMode.Smooth => 48, PerformanceMode.Economy => 24, _ => 32 }) * 1024L * 1024;
    void ClearDecodedCovers()
    {
        decodedCovers.Trim(0);
        // Detached requests may still serve mounted controls, but cannot
        // populate the new cache or be joined by newly loaded cards.
        decoding.Clear();
    }

    async Task<BitmapImage?> ThumbnailBitmap(string url, int width, bool offline, bool personal, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = new CoverKey(url, width, offline);
        if (personal) return await ReadThumbnail(key, true, token);
        if (decodedCovers.Find(key) is { } cached) return cached;
        if (!decoding.TryGetValue(key, out var job))
        {
            job = new DecodeWork();
            decoding.Add(key, job);
            job.Result = ReadThumbnail(key, false, job.Cancel.Token);
        }
        else joinedDecodes++;
        job.Readers++;
        try
        {
            var picture = await job.Result.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (picture != null && !job.Stored && decoding.GetValueOrDefault(key) == job)
            {
                job.Stored = true;
                decodedCovers.Store(key, picture, DecodedBudget);
            }
            return picture;
        }
        finally
        {
            if (--job.Readers == 0)
            {
                if (decoding.GetValueOrDefault(key) == job) decoding.Remove(key);
                if (!job.Result.IsCompleted) job.Cancel.Cancel();
                job.Cancel.Dispose();
            }
        }
    }
    async Task<BitmapImage?> ReadThumbnail(CoverKey key, bool personal, CancellationToken token)
    {
        var bytes = key.Offline ? await covers.TryReadPreviewAsync(key.Url, token)
            : await covers.PreviewAsync(key.Url, token, personal);
        if (bytes == null) return null;
        await WaitForScroll(token);
        await decodeSlots.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var bitmap = await Decode(bytes, key.Width);
            token.ThrowIfCancellationRequested();
            return bitmap;
        }
        finally { decodeSlots.Release(); }
    }
}
