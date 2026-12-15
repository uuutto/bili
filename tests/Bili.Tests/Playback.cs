using Bili.Core;
using System.Text.Json;

internal static partial class Test
{
    static void PlaybackTests()
    {
        Check(Address.TryParse("https://www.bilibili.com/video/av123?t=0", false, out var explicitZero) &&
            Address.TryParse("av123", false, out var withoutTime) && explicitZero != withoutTime, "explicit zero differs from an absent timestamp");
        var first = video with
        {
            Parts = [new(1, 10, "一", 100), new(2, 11, "二", 134)],
            Duration = 100
        };
        var second = first.AtPage(2);
        var other = video with
        {
            Id = "BV11pCEzHEA2"
        };
        var live = video with
        {
            Kind = MediaKind.Live,
            Id = "12"
        };
        var queue = new PlaybackQueue();
        Check(queue.Put(first) && queue.Put(second) && queue.Count == 2, "queue distinguishes parts");
        Check(!queue.Put(first) && queue.Count == 2, "adding a duplicate does not move it");
        Check(queue.Put(other, true) && queue.Items[0] == other, "insert next precedes ordinary queue");
        Check(queue.Put(second, true) && queue.Items[0] == second && queue.Count == 3, "next promotes an existing part");
        Check(!queue.Put(live) && !queue.Put(first with
        {
            Kind = MediaKind.Post
        }), "queue accepts only finite media");
        Check(!queue.Move(-1, 0) && !queue.Move(0, 4) && queue.Move(2, 0) && queue.Items[0] == first, "queue supports bounded reorder");
        Check(queue.Remove(first) && !queue.Remove(first) && queue.Items[0] == second, "manual play removes only its part");
        Check(queue.Next(first, true) == second && queue.Count == 2, "explicit queue takes priority and peek does not consume");
        Check(!queue.ApplyOrder([first, second]) && !queue.ApplyOrder([second, second]) &&
            !queue.ApplyOrder([other]) && queue.Items[0] == second, "drag cannot import, duplicate or silently lose a queue item");
        Check(queue.ApplyOrder([other with { Title = "unknown" }, second]) && ReferenceEquals(queue.Items[0], other) && queue.Items[1] == second,
            "drag reorder uses only original queue objects");
        queue.Clear();
        Check(queue.Next(first, false) == null && queue.Next(first, true)?.PartKey == second.PartKey && queue.Next(second, true) == null, "optional next part stops at the last part");
        Check(PlaybackPolicy.Resume(0, 12, 90) == 0 && Address.Watch(first, 0).EndsWith("?t=0", StringComparison.Ordinal), "explicit zero plays from the start");
        Check(PlaybackPolicy.Resume(34, 23, 100) == 34 && PlaybackPolicy.Resume(null, 23, 100) == 23, "explicit timestamp wins over saved position");
        Check(PlaybackPolicy.Resume(null, 98, 100) == 0 && PlaybackPolicy.Resume(null, 25, 0) == 25 && PlaybackPolicy.Resume(null, -2, 5) == 0, "resume skips endings and accepts unknown duration");
        Check(PlaybackPolicy.Retry(84.8, 3) == 84 && PlaybackPolicy.Retry(double.NaN, 13) == 13 && PlaybackPolicy.Retry(0, 12) == 12, "login or retry carries the current clock or falls back to original start");
        Check(PlaybackPolicy.Progress(0.2, 100) == 0 && PlaybackPolicy.Progress(40.8, 100) == 40 && PlaybackPolicy.Progress(99, 100) == -1, "short starts, real positions and completed media are distinct");
        Check(PlaybackPolicy.Progress(double.PositiveInfinity, 100) == 0 && PlaybackPolicy.Progress(10, double.NaN) == 0, "reject invalid clocks");
        Check(PlaybackPolicy.Quality(80, [16, 64, 112]) == 64 && PlaybackPolicy.Quality(-1, [16, 80, 112]) == 112 && PlaybackPolicy.Quality(0, [16, 80]) == 0, "quality cap, highest available, automatic");
        Check(PlaybackPolicy.Quality(16, [32, 64]) == 0 && PlaybackPolicy.Quality(-1, []) == 0, "unavailable quality falls back to auto");
        var legacy = JsonSerializer.Deserialize<Preferences>("{}")!;
        Check(legacy.Performance == PerformanceMode.Balanced && legacy.ResumePlayback && legacy.AutoParts && !legacy.EdgeSeek && legacy.Speed == 1 && legacy.Volume == -1, "existing profiles have non-disruptive defaults");
        Check(PlaybackPolicy.Comments(legacy, true, false) && !PlaybackPolicy.Comments(legacy, true, true), "balanced live follows preference and minimal mode");
        var eco = legacy with
        {
            Performance = PerformanceMode.Economy,
            VideoDanmaku = true,
            PreferredQuality = 80
        };
        var fast = eco with
        {
            Performance = PerformanceMode.Smooth
        };
        Check(!PlaybackPolicy.Comments(eco, false, false) && !PlaybackPolicy.Comments(eco, true, false), "economy starts without comments");
        Check(PlaybackPolicy.Preload(eco) == 0 && PlaybackPolicy.Preload(fast) > PlaybackPolicy.Preload(legacy), "preload tracks performance mode");
        Check(PlaybackPolicy.VideoPreference(eco, true) == 16 && PlaybackPolicy.VideoPreference(eco, false) == 80 && PlaybackPolicy.VideoPreference(fast, true) == 80, "economy mini uses temporary low setting only");
        Check(PlaybackPolicy.LowLive(legacy, true, false) && !PlaybackPolicy.LowLive(legacy, false, true) &&
            !PlaybackPolicy.LowLive(legacy with
            {
                MinimalEconomy = false
            }, true, true) && PlaybackPolicy.LowLive(eco, false, true),
            "independent minimal live economy and compact global economy");
        Check(PlaybackPolicy.Fade(eco, true) == 0 && PlaybackPolicy.Fade(legacy, true) > 0 &&
            PlaybackPolicy.Fade(fast, true) > PlaybackPolicy.Fade(legacy, true) && PlaybackPolicy.Fade(fast, false) == 0,
            "animation respects performance preference and system suppression");
        Check(PlaybackPolicy.ThumbnailWidth(eco, 220, 1, 640) <= 224 &&
            PlaybackPolicy.ThumbnailWidth(legacy, 220, 1.5, 640) >= 330 &&
            PlaybackPolicy.ThumbnailWidth(fast, 640, 2, 640) == 640, "scale-aware and capped thumbnail decoding");
        Check(PlaybackPolicy.DoubleTap(.1, true) == -10 && PlaybackPolicy.DoubleTap(.9, true) == 10 && PlaybackPolicy.DoubleTap(.45, true) == 0 && PlaybackPolicy.DoubleTap(.9, false) == 0, "optional edge seek leaves the center and defaults alone");
        using var db = new LocalStore(Path.Combine(folder, "progress"));
        db.Save(eco with
        {
            Speed = 1.5,
            Volume = 35,
            AutoParts = false,
            EdgeSeek = true
        });
        var prefs = db.LoadPreferences();
        Check(prefs.Speed == 1.5 && prefs.Volume == 35 && !prefs.AutoParts && prefs.EdgeSeek && prefs.PreferredQuality == 80 && prefs.Performance == PerformanceMode.Economy, "playback preferences persist");
        db.Save(prefs with
        {
            Speed = 99,
            Volume = 500,
            Performance = (PerformanceMode)110,
            PreferredQuality = -5
        });
        var sane = db.LoadPreferences();
        Check(sane.Speed == 1 && sane.Volume == -1 && sane.Performance == PerformanceMode.Balanced && sane.PreferredQuality == 0, "corrupt preference fields normalized");
        db.Add(PageId.History, first);
        db.SavePosition(first, 41);
        db.SavePosition(second, 19);
        Check(db.Position(first) == 41 && db.Position(second) == 19 && db.Watched(first) == 41, "positions separated by page");
        db.Finish(first);
        Check(db.Watched(first) == 100 && db.Position(first) == 0 && db.Position(second) == 19, "completed part shows full bar and restarts from beginning");
        db.Remove(PageId.History, second);
        Check(db.Watched(first) == 0 && db.Position(second) == 0, "delete history clears all part positions");
    }
}
