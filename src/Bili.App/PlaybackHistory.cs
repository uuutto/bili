using Windows.Media.Playback;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    bool watching, completed;
    long nextPositionSave;
    int RetryPosition() => now?.IsLive != false ? 0 : PlaybackPolicy.Retry(
        web?.Position ?? media?.PlaybackSession.Position.TotalSeconds ?? 0, startAt);

    void ResetWatchState()
    {
        CancelNext();
        watching = completed = endPending = false;
        nextPositionSave = 0;
        lastPosition = -1;
    }

    void RearmOnReplay(double position, double duration)
    {
        if (!completed || !(duration > 0 && position >= 0 && position < duration - Math.Min(.5, duration * .1)))
            return;
        completed = endPending = false;
        if (prefs.StoreHistory && prefs.ResumePlayback) db.SetRecovery(now);
        lastPosition = -1;
        nextPositionSave = Environment.TickCount64 + 5000;
    }

    void MarkWatching()
    {
        if (now == null || !shownStream || closing || completed || watching)
            return;
        watching = true;
        if (HasProfile) pages[PageId.History].FreshUntil = 0;
        if (!prefs.StoreHistory)
            return;
        double duration = media?.PlaybackSession.NaturalDuration.TotalSeconds ?? web?.Duration ?? 0;
        var item = duration is > 0 and <= 604800 && !now.IsLive
            ? now with
            {
                Duration = (int)Math.Ceiling(duration)
            } : now;
        db.Add(PageId.History, item);
        if (prefs.ResumePlayback) db.SetRecovery(item);
        nextPositionSave = Environment.TickCount64 + 5000;
    }

    void SavePosition()
    {
        if (!prefs.StoreHistory || now == null || now.IsLive || !shownStream || !watching || completed)
            return;
        try
        {
            double pos = web?.Position ?? media?.PlaybackSession.Position.TotalSeconds ?? 0;
            double full = web?.Duration ?? media?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;
            if (full <= 0 || !double.IsFinite(full))
                return;
            int sec = PlaybackPolicy.Progress(pos, full);
            // A partial start should not erase a valid bookmark if playback
            // never made it past the initial load, autoplay gate or seek.
            if (sec == lastPosition || sec == 0 && lastPosition == -1)
                return;
            if (sec < 0)
                db.Finish(now);
            else
                db.SavePosition(now, sec);
            lastPosition = sec;
        }
        catch (Exception error) { App.Log(error); }
    }

    void SaveWebClock()
    {
        if (completed && web is { Paused: false } active)
            RearmOnReplay(active.Position, active.Duration);
        if (!watching || completed || !prefs.StoreHistory || Environment.TickCount64 < nextPositionSave)
            return;
        nextPositionSave = Environment.TickCount64 + 5000;
        SavePosition();
    }

    void CompletePlayback()
    {
        if (completed || now == null || now.IsLive || !shownStream || closing || !watching)
            return;
        ReportNativePosition(flush:true, finished:true);
        completed = true;
        if (prefs.StoreHistory && prefs.ResumePlayback) db.SetRecovery(null);
        if (prefs.StoreHistory)
            db.Finish(now);
        if (modal)
            endPending = true;
        else
            AdvancePlayback(false);
    }
    void ResumePendingAdvance()
    {
        if (!modal && !closing && (endPending || pendingSiteTarget != null))
        {
            var target = pendingSiteTarget;
            pendingSiteTarget = null;
            endPending = false;
            int current = generation;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation != current || closing || modal)
                    return;
                if (target != null)
                    OpenTarget(target, keepWindow: true);
                else if (completed)
                    AdvancePlayback(false);
            });
        }
    }

    void ObserveNativeMotion(MediaPlaybackSession session, object args)
    {
        // Attach only until actual media motion confirms a successful open.
        if (session.PlaybackState != MediaPlaybackState.Playing || session.Position.TotalSeconds <= .04)
            return;
        session.PositionChanged -= ObserveNativeMotion;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (media?.PlaybackSession != session) return;
            if (nativeStream != null)
            {
                timing.Motion = timing.Elapsed;
                covers.PrioritizePlayback(false);
            }
            MarkWatching();
            StartNativeSocial();
        });
    }
}
