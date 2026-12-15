namespace Bili.Desktop;

internal sealed partial class Shell
{
    CacheQueue.VerifiedFile? verifiedFile;
    long nextLargeFileCheck;

    bool PrepareLargeFile(double position, double duration)
    {
        // Ordinary queue and online preparation retain their own thresholds.
        // Look for large local copies at most once per second, in memory only.
        double remaining = (duration - position) / Math.Clamp(prefs.Speed, .5, 3);
        if (lowHeadroom || !(duration is > 0 and <= 604800 && position >= duration * .5 &&
            duration - position <= 40 && remaining is > 0 and <= 40)) return false;
        if (nextTarget != null) return cache.ShouldPrepareEarly(nextTarget, remaining);
        if (modal || PlaybackPaused || Environment.TickCount64 < nextLargeFileCheck) return false;
        nextLargeFileCheck = Environment.TickCount64 + 1000;
        return Upcoming() is { } next && cache.ShouldPrepareEarly(next.PartKey, remaining);
    }
}
