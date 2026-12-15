namespace Bili.Desktop;

internal sealed partial class Shell
{
    string? nextTarget;
    BrowserContext? nextContext;
    CancellationTokenSource? nextWork;
    Task<Item?>? nextRead;
    Item? nextDetails => nextRead is { IsCompletedSuccessfully: true } ? nextRead.Result : null;
    sealed record PreparedRead(Task<Item?> Result, CancellationTokenSource? Work);
    long nextDeadline;
#if BILI_QA
    bool usedNextDetails;
#endif

    bool NextAllowed => prefs.PrepareNext && prefs.Performance != PerformanceMode.Economy &&
        !memoryTight && !closing && !endingSession && !checkingAccount && loginWindow == null &&
        (!minimized || miniMode) && web?.PromptVisible != true &&
        (web?.PlayerContext is not { } context || context.Profile == (HasProfile ? account!.Profile : null));

    void CancelNext(bool handOffFile = false)
    {
        if (nextTarget == null) return;
        nextTarget = null;
        nextRead = null;
        nextContext = null;
        nextWork?.Cancel();
        nextWork?.Dispose();
        nextWork = null;
        if (!handOffFile) cache.ForgetPrepared();
    }

    PreparedRead? TakeNext(Item item)
    {
        bool match = nextTarget != null && nextTarget == item.PartKey && NextAllowed && nextContext == PlaybackContext() &&
            Environment.TickCount64 < nextDeadline;
        PreparedRead? result = null;
        if (match && nextRead is { } read)
        {
            result = new(read, nextWork);
            nextWork = null; // ownership follows the next player, including unfinished requests
        }
        CancelNext(match);
#if BILI_QA
        usedNextDetails = result != null;
#endif
        return result;
    }

    bool ShouldPrepareNext(Item current, double position, double duration)
    {
        if (!double.IsFinite(position) || duration is not (> 0 and <= 604800) || position < duration * .5 || position >= duration) return false;
        if (PlaybackPolicy.NearEnd(position, duration)) return true;
        if (lowHeadroom || duration - position > (prefs.Performance == PerformanceMode.Smooth ? 20 : 16)) return false;
        // Ordered queues have a known destination, unlike unrelated recommendations.
        return playQueue.Count > 0 || laterSource != null && Upcoming() is { } next && next.PartKey != current.PartKey;
    }

    void ConsiderNext()
    {
        if (!watching || completed || !shownStream || now is not { IsLive: false } current || playerWork == null || !NextAllowed)
        {
            CancelNext();
            return;
        }
        // Keep the frequent clock path allocation-free until the final seconds.
        var position = web?.Position ?? media?.PlaybackSession.Position.TotalSeconds ?? 0;
        var duration = web?.Duration ?? media?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;
        if (!ShouldPrepareNext(current, position, duration) && !PrepareLargeFile(position, duration))
        {
            if (position < duration) CancelNext();
            return;
        }
        if (nextTarget != null || modal || PlaybackPaused || Upcoming() is not { } next) return;
        nextTarget = next.PartKey;
        nextContext = PlaybackContext();
        nextDeadline = Environment.TickCount64 + 60_000;
        if (cache.Find(next) is { } file)
        {
            cache.Prepare(file, (duration - position) / Math.Clamp(prefs.Speed, .5, 3));
            return;
        }
        if (next.Kind != MediaKind.Video || !Address.Bv(next.Id)) return;
        if (!playingFromCache && current.Id == next.Id && current.Parts.Any(p => p.Number == next.Page))
        {
            nextRead = Task.FromResult<Item?>(current.AtPage(next.Page));
            return;
        }
        nextWork = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        nextRead = ReadNext(next, nextWork.Token);
    }

    async Task<Item> ResolveDetails(Item item, PreparedRead? prepared, CancellationToken token)
    {
        if (prepared != null)
        {
            using var cancel = token.Register(() => prepared.Work?.Cancel());
            var detail = await prepared.Result;
            token.ThrowIfCancellationRequested();
            if (detail?.PartKey == item.PartKey)
            {
                preparedHits++;
                return detail;
            }
        }
        return await GetPlaybackDetails(item, token);
    }

    async Task<Item?> ReadNext(Item item, CancellationToken token)
    {
        try
        {
#if BILI_QA
            if (UsingOfflinePlayer)
            {
                await Task.Delay(120, token);
                token.ThrowIfCancellationRequested();
                return item;
            }
#endif
            var details = await catalog.DetailAsync(new Target(item.Kind, item.Id, item.Page), item, token, background: true);
            if (!token.IsCancellationRequested && details.PartKey == item.PartKey) return details;
        }
        catch (Exception e) when (e is OperationCanceledException or CatalogError or HttpRequestException or IOException) { }
        catch (Exception e) { App.Log(e); }
        return null;
    }
}
