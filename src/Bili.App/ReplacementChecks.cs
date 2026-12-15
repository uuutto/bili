#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task PositionChecks()
    {
        mutedForCheck = true;
        db.SavePosition(FixtureVideo, 7);
        OpenTarget(new Target(MediaKind.Video, "av90210"));
        var initialWatch = watch;
        var initialScreen = screen;
        var initialTools = watchTools;
        var initialCaption = captionArea;
        var title = (captionArea as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault();
        AssertQA(initialScreen != null && title?.Text == "av90210", "unresolved link is visible before metadata arrives");
        await Until(() => shownStream && web?.Visible == true);
        bool canonical = now?.Id == FixtureVideo.Id && web!.View!.Source.Contains("t=7", StringComparison.Ordinal);
        AssertQA(watch == initialWatch && screen == initialScreen && watchTools == initialTools && captionArea == initialCaption,
            "resolving the AV link preserves the player, tools and caption tree");
        AssertQA(title!.Text == FixtureVideo.Title && Descendant<TextBlock>(captionArea!, t => t.Text.Contains(FixtureVideo.Author)) != null,
            "metadata updates the existing title and byline");
        await Until(() => Descendant<Button>(captionArea!, b => AutomationProperties.GetName(b) == "分 P  1 / 2") != null, 3000);
        var initialBar = deck;
        InvokeButton(laterAction!);
        await Until(() => db.Contains(PageId.Later, FixtureVideo), 3000);
        AssertQA(screen == initialScreen && deck == initialBar && AutomationProperties.GetName(laterAction!) == "已加入本机",
            "watch later acts on the resolved BV and updates without replacing the player bar");
        InvokeButton(laterAction!);
        await Until(() => !db.Contains(PageId.Later, FixtureVideo), 3000);
        EndPlayback();
        db.SavePosition(FixtureVideo, 7);
        if (!Address.TryParse(FixtureVideo.PublicUrl + "?t=0", false, out var zero))
            throw new Exception("Missing test target");
        OpenTarget(zero);
        await Until(() => shownStream && web?.Visible == true);
        bool fromStart = startAt == 0 && web!.Position < 3;
        EndPlayback();
        async Task<double> PlayAt(int second)
        {
            OpenItem(Item.Local(SamplePath), second);
            await Until(() => shownStream && media != null);
            await Task.Delay(250);
            media!.Pause();
            double actual = media.PlaybackSession.Position.TotalSeconds;
            EndPlayback();
            return actual;
        }
        double first = await PlayAt(1), last = await PlayAt(18);
        LogTest($"Canonical bookmark={canonical}, explicit zero={fromStart}, local at 1={first:F2} at 18={last:F2}");
        AssertQA(canonical, "resolved AV target uses the canonical BV part bookmark");
        AssertQA(fromStart, "explicit zero overrides local history");
        AssertQA(first is >= .98 and < 2.8 && last is >= 17.95 and < 20, "explicit native timestamps are independent of resume cutoffs");
    }

    async Task ReplayChecks()
    {
        prefs = prefs with { AutoParts = false };
        var host = await FixtureStart();
        await CheckMotion("first pass");
        await host.SeekAsync(19.2);
        await Until(() => completed);
        await host.ProbePlayer("(()=>{const v=document.querySelector('video');v.currentTime=7;v.play();})()");
        await CheckMotion("replay from middle");
        bool webReplay = !completed;
        EndPlayback();
        int saved = db.Position(FixtureVideo);
        var file = Item.Local(SamplePath);
        OpenItem(file);
        await Until(() => watching && shownStream && media != null);
        transport!.Seek(19.2);
        await Until(() => completed);
        transport.Seek(7);
        media!.Play();
        await Until(() => media!.PlaybackSession.Position.TotalSeconds is >= 8 and < 15);
        bool nativeReplay = !completed;
        EndPlayback();
        LogTest($"Replay from middle web={webReplay} at {saved}, native={nativeReplay} at {db.Position(file)}");
        AssertQA(webReplay && saved is >= 7 and < 16, "online replay rearms history after a completed part");
        AssertQA(nativeReplay && db.Position(file) is >= 7 and < 16, "native replay rearms history after a completed part");
    }

    async Task PromptGuardChecks()
    {
        var host = await FixtureStart();
        await CheckMotion("before prompt");
        ToggleMini();
        await RevealChecks();
        await host.ProbePlayer("""
            (()=>{const d=document.body.appendChild(document.createElement('div'));d.className='bili-mini-mask';
              d.style='position:fixed;inset:0;z-index:999999;background:#444';})()
            """);
        await Task.Delay(390);
        ShowScreenControls();
        bool guarded = screenPopup?.IsOpen != true;
        await host.ProbePlayer("document.querySelector('.bili-mini-mask').remove()");
        await Task.Delay(400);
        await RevealChecks();
        RestoreMain();
        await ShowNativeSiteControls(true);
        await host.ProbePlayer("""
            (()=>{ const root=document.querySelector('#bilibili-player');
              const c=root.querySelector('.bpx-player-container');
              root.appendChild(document.createElement('button')).className='bpx-player-ctrl-web';
              root.querySelector('button').onclick=()=>{c.dataset.screen='web'};
              c.dataset.screen='normal';
            })()
            """);
        await Task.Delay(730);
        string? fitted = await host.ProbePlayer("document.querySelector('.bpx-player-container').dataset.screen");
        LogTest($"Concealed over prompt={guarded}, refit={fitted}");
        AssertQA(guarded, "site prompt conceals even a previously open floating toolbar");
        AssertQA(fitted == "\"web\"", "leaving station web mode is guarded and refitted");
        EndPlayback();
    }

    async Task ReplacementChecks()
    {
        var host = await FixtureStart();
        await CheckMotion("before media replacement");
        await RevealChecks();
        var clock = timeline!;
        var slider = TimelineIn(CurrentControls)!;
        clock.BeginDrag();
        slider.Value = 15;
        await host.ProbePlayer("""
            (()=>{ const old=document.querySelector('video'); const v=old.cloneNode(true);
              v.removeAttribute('autoplay');v.muted=true;v.preload='auto'; old.pause();old.replaceWith(v);v.load();
            })()
            """);
        await Task.Delay(840);
        clock.EndDrag();
        await Task.Delay(510);
        await RevealChecks();
        var activeSlider = TimelineIn(CurrentControls);
        AssertQA(slider != activeSlider && !slider.IsLoaded && activeSlider is { IsLoaded: true, IsEnabled: true, ActualWidth: > 200 },
            "replacement detaches old slider and presents working new timeline");
        double pos = await FixtureRead(host, "currentTime");
        await host.SeekAsync(7.2);
        await Until(() => host.Position is >= 7 and < 8);
        host.View!.Reload();
        await Until(() => !host.Visible);
        await Until(() => host.Visible && shownStream && host.SoundReady, 10000);
        int bookmark = db.Position(FixtureVideo);
        await host.ProbePlayer("history.pushState({}, '', '?p=2')");
        await Task.Delay(1200);
        LogTest($"Obsolete drag landed at {pos:F2}, reload bookmark={bookmark}, new part={now?.Page}");
        AssertQA(pos < 1, "drag from the prior media element cannot seek its replacement");
        AssertQA(bookmark == 7, "document reload saves the previous media clock before teardown");
        AssertQA(host.View == null && now?.Page == 2, "same-document part change opens a new tracked playback session");
        EndPlayback();
    }
}
#endif
