#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task CoverMemoryChecks()
    {
        Navigate(PageId.Settings);
        await Task.Delay(250);
        memorySample.Stop();
        ApplyBudget(false);
        ClearDecodedCovers();
        const string url = "https://i0.hdslb.com/bfs/archive/1234567890123456789012345678901234567890.jpg";
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "Morning.jpg"), covers.CachePath(url), true);

        // Join the disk read deterministically before either consumer resumes.
        using var drop = new CancellationTokenSource();
        long joined = joinedDecodes;
        scrollingUntil = Environment.TickCount64 + 200;
        var abandoned = ThumbnailBitmap(url, 320, true, false, drop.Token);
        var retained = ThumbnailBitmap(url, 320, true, false, lifetime.Token);
        drop.Cancel();
        bool canceled = false;
        try { await abandoned; }
        catch (OperationCanceledException) { canceled = true; }
        var bitmap = await retained ?? throw new InvalidOperationException("No decoded thumbnail");
        AssertQA(canceled && joinedDecodes == joined + 1 && decoding.Count == 0, "joined thumbnail survives one reader leaving");
        var cost = DecodedCovers.Cost(bitmap.PixelWidth, bitmap.PixelHeight);
        AssertQA(cost > 0 && decodedCovers.Bytes == cost, "decoded dimensions charged to LRU budget");

        long hits = decodedCovers.Hits;
        var again = await ThumbnailBitmap(url, 320, true, false, lifetime.Token);
        AssertQA(ReferenceEquals(again, bitmap) && decodedCovers.Hits == hits + 1, "returning card skips file read and decode");
        var personal = await ThumbnailBitmap(url, 320, true, true, lifetime.Token);
        AssertQA(personal != null && !ReferenceEquals(personal, bitmap) && decodedCovers.Hits == hits + 1 &&
            decodedCovers.Bytes == cost, "personal thumbnail bypasses public memory cache");
        var small = await ThumbnailBitmap(url, 160, true, false, lifetime.Token);
        AssertQA(small != null && !ReferenceEquals(small, bitmap), "different decode widths are separate");
        var online = await ThumbnailBitmap(url, 320, false, false, lifetime.Token);
        AssertQA(online != null && !ReferenceEquals(online, bitmap), "offline reads never join online work");

        var check = new DecodedCovers();
        var a = new CoverKey("a", 320, true);
        var b = new CoverKey("b", 320, true);
        var c = new CoverKey("c", 320, true);
        check.Store(a, bitmap, 2 * cost);
        check.Store(b, bitmap, 2 * cost);
        _ = check.Find(a);
        check.Store(c, bitmap, 2 * cost);
        AssertQA(check.Bytes == 2 * cost && check.Find(b) == null && check.Find(a) == bitmap &&
            check.Find(c) == bitmap, "least recently used entry evicted first");
        AssertQA(DecodedCovers.Cost(0, 0) == 0 && DecodedCovers.Cost(4096, 4096) == 0 &&
            DecodedCovers.Cost(int.MaxValue, int.MaxValue) == 0, "oversized, overflowing and unknown dimensions skipped");

        scrollingUntil = Environment.TickCount64 + 150;
        var old = ThumbnailBitmap(url, 256, true, false, lifetime.Token);
        ClearDecodedCovers();
        AssertQA(await old != null && decodedCovers.Bytes == 0, "discarded in-flight work cannot refill cache after cleanup");
        _ = await ThumbnailBitmap(url, 256, true, false, lifetime.Token);
        AssertQA(decodedCovers.Bytes > 0 && decodedCovers.Bytes <= DecodedBudget, "cache recovers after manual trim");
        ApplyBudget(true);
        AssertQA(decodedCovers.Bytes == 0 && DecodedBudget == 0, "memory pressure empties retained surfaces");
        _ = await ThumbnailBitmap(url, 320, true, false, lifetime.Token);
        AssertQA(decodedCovers.Bytes == 0, "visible images still decode during pressure without retention");
        ApplyBudget(false);
        AssertQA(DecodedBudget == 32L * 1024 * 1024, "balanced 32 MiB budget resumes");
        _ = await ThumbnailBitmap(url, 320, true, false, lifetime.Token);
        suspendedFeed = true;
        AssertQA(DecodedBudget == 3L * 1024 * 1024, "parked balanced feed releases all but 3 MiB of covers");
        suspendedFeed = false;
        AssertQA(DecodedBudget == 32L * 1024 * 1024, "restoring the feed restores its cover budget");
        ResetLibraries();
        AssertQA(decodedCovers.Bytes == 0, "profile change forgets shared covers");
    }
}
#endif
