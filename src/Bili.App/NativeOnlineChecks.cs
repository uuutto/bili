#if BILI_QA
using System.Diagnostics;
using Windows.Media.Playback;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    BrowserContext? qaNativeContext;

    async Task CheckOnlineEngine(string scenario)
    {
        bool hd = scenario == "native-hd";
        bool native = hd || scenario is "native-online" or "native-handoff";
        bool fallback = scenario == "native-fallback";
        mutedForCheck = true;
        if (fallback)
        {
            Navigate(PageId.Settings);
            await Task.Delay(240);
            var toggle = Descendant<ToggleSwitch>(pageHost, t => AutomationProperties.GetName(t) == "原生点播");
            AssertQA(toggle is { IsOn:true }, "new profiles prefer native playback");
            toggle!.IsOn = false;
            AssertQA(!db.LoadPreferences().NativeVod, "explicit web setting persists");
            toggle.IsOn = true;
            AssertQA(db.LoadPreferences().NativeVod, "native setting persists");
            Navigate(PageId.Home);
            await Task.Delay(240);
        }
        else SetPreference(prefs with { NativeVod = native, PreferredQuality = hd ? 80 : 0 });
        if (hd)
        {
            // Explicit opt-in test only. Keep the real profile out of the test
            // ledger, library, fallback player, history and logout paths.
            var rootPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bili");
            var ledger = new AccountLedger(Path.Combine(rootPath, "WebAccounts", Address.Hash(rootPath.ToUpperInvariant())[..24]));
            AssertQA(ledger.Active, "existing local account session");
            qaNativeContext = new BrowserContext(ledger.BrowserRoot, ledger.Profile);
            var status = await qaNativeContext.CheckAsync(Handle, lifetime.Token);
            AssertQA(status.State == LoginState.Verified, "account verified for HD test");
        }
        var clip = new Item { Kind = MediaKind.Video, Id = hd ? "BV13RCCzqEUX" : "BV11pCEzHEA2", Title = "起播对照" };
        bool benchmark = hd && Environment.GetEnvironmentVariable("BILI_HD_BENCHMARK") == "1";
        using var process = benchmark ? Process.GetCurrentProcess() : null;
        double cpuAtClick = process?.TotalProcessorTime.TotalMilliseconds ?? 0;
        var click = Stopwatch.StartNew();
        OpenItem(clip, allowResume:false);
        long pixels = -1, motion = -1;
        double first = 0;
        while (click.ElapsedMilliseconds < 24000 && playerWork != null)
        {
            if (shownStream && screen is { IsLoaded:true, ActualWidth: > 10 } area && posterPopup == null)
            {
                if (motion < 0)
                {
                    var pos = media?.PlaybackSession is { PlaybackState: MediaPlaybackState.Playing } session
                        ? session.Position.TotalSeconds : await FramePosition();
                    if (pos > .04) { first = pos; motion = click.ElapsedMilliseconds; }
                }
                if (pixels < 0)
                {
                    var crop = new Windows.Foundation.Rect(area.ActualWidth * .18, area.ActualHeight * .32,
                        area.ActualWidth * .64, area.ActualHeight * .32);
                    var sample = await WindowChecks.Read(this, area, crop);
                    if (sample.Spread > 40 && sample.Dark < 99)
                    {
                        pixels = click.ElapsedMilliseconds;
                        LogTest($"Window {sample}");
                    }
                }
                if (pixels >= 0 && motion >= 0) break;
                if (web?.PromptVisible == true && web.Paused) break;
            }
            await Task.Delay(20);
        }
        if (process != null)
        {
            process.Refresh();
            double startCpu = process.TotalProcessorTime.TotalMilliseconds - cpuAtClick;
            LogTest(FormattableString.Invariant($"StartCpuMs={startCpu:F3} LP={Environment.ProcessorCount}"));
        }
        var s = media?.PlaybackSession;
        string? size = s != null ? $"{s.NaturalVideoWidth}x{s.NaturalVideoHeight}" : web == null ? null :
            await web.ProbePlayer("(()=>{const v=document.querySelector('#bilibili-player video,#bilibili-player bwp-video');return v ? [v.videoWidth,v.videoHeight] : null})()");
        LogTest($"Online ms engine={timing.Mode} details={timing.Details} source={timing.Navigation} ready={timing.Ready} pixels={pixels} motion={motion} size={size}");
        AssertQA(native ? web == null && media != null && !standby.Occupied : web != null && media == null, "requested engine active without parallel renderer");
        AssertQA(shownStream && motion >= 0 && pixels >= 0,"visible image and moving clock");
        if (native)
        {
            var tracks = media?.Source as MediaPlaybackItem;
            LogTest($"DASH qn={nativeStream?.Dash?.Quality} audio={tracks?.AudioTracks.Count} video={tracks?.VideoTracks.Count} segments={nativeStream?.AudioSegments}/{nativeStream?.VideoSegments}");
            AssertQA(tracks?.AudioTracks.Count == 1 && tracks.AudioTracks.SelectedIndex == 0 && tracks.VideoTracks.Count == 1 &&
                nativeStream is { AudioSegments: > 0, VideoSegments: > 0 }, "audio and video segments delivered to one native playback item");
        }
        if (hd) AssertQA(nativeStream?.Dash?.Quality == 80 && nativeStream.Profile == qaNativeContext?.Profile && s is { NaturalVideoWidth:1920, NaturalVideoHeight:1080 }, "actual native 1920x1080");
        if (fallback) AssertQA(timing.Mode.Contains("回退"), "missing public source falls back once");
        await Task.Delay(1250);
        double next = s?.Position.TotalSeconds ?? await FramePosition();
        LogTest($"Clock {first:F2} -> {next:F2}");
        AssertQA(next > first + .7, "online progress confirmed");
        if (process != null)
        {
            await MeasureNativePlayback(process, s!);
            EndPlayback();
            AssertQA(media == null && web == null && nativeStream == null, "all playback references released");
            return;
        }
        if (native)
        {
            AssertQA(timing.Motion > 0 && watchDetails?.Byline?.Text.Contains("原生点播") == true, "native engine identified and progress recorded");
            AssertQA(s!.CanSeek && s.NaturalDuration.TotalSeconds > 90, "seekable full clip");
            transport!.Seek(76);
            await Until(() => s.Position.TotalSeconds is > 76.5 and < 86 && s.PlaybackState == MediaPlaybackState.Playing,12000);
            AssertQA(media?.Source is MediaPlaybackItem afterSeek && afterSeek.AudioTracks.SelectedIndex == 0 &&
                web == null, "native seek resumes with audio selected and without fallback");
            AssertQA(deck?.Quality.Visibility == Visibility.Visible, "DASH quality is available in the control bar");
            transport.Toggle();
            await Until(() => s.PlaybackState == MediaPlaybackState.Paused);
            if (!hd)
            {
                ToggleMini();
                await Until(() => miniMode);
                ToggleMini();
                await Until(() => !miniMode);
                AssertQA(media?.PlaybackSession == s && s.PlaybackState == MediaPlaybackState.Paused, "PiP round trip preserves native player and pause");
            }
            if (scenario == "native-online")
            {
                await Until(() => deck?.Quality.IsLoaded == true);
                await ShowQualities(deck!.Quality);
                var low = ((StackPanel)qualityFlyout!.Content).Children.OfType<Button>()
                    .First(b => AutomationProperties.GetName(b).StartsWith("360P", StringComparison.Ordinal));
                InvokeButton(low);
                await Until(() => shownStream && nativeStream?.Dash?.Quality == 16 && media?.PlaybackSession != s);
                await Until(() => media!.PlaybackSession.Position.TotalSeconds is > 74 and < 82 &&
                    media.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
                AssertQA(prefs.PreferredQuality == 16 && web == null, "DASH switch preserves pause, position and selected quality");
            }
            if (scenario == "native-handoff")
            {
                // Restoring the main window rebuilds the ScrollViewer template
                // on the next layout pass, after miniMode has already changed.
                Button? official = null;
                await Until(() => (official = Descendant<Button>(playHost, b =>
                    b.IsLoaded && AutomationProperties.GetName(b) == "切回官方播放")) != null, 3500);
                AssertQA(official!.IsEnabled, "switch to official button present");
                int position = RetryPosition();
                InvokeButton(official!);
                await Until(() => web?.View != null && media == null, 10000);
                AssertQA(nativeStream == null && startAt == position && prefs.NativeVod, "site handoff retains resume target and preference");
                await Until(() => web?.Visible == true && shownStream, 22000);
                await Until(() => web!.Position >= position - 1 && web.Position < position + 12, 8500);
                await CheckMotion("after official handoff");
            }
        }
        if (hd)
        {
            var signed = qaNativeContext!;
            var viewerStatus = await signed.CheckAsync(Handle, lifetime.Token);
            var state = await signed.RelationAsync(Handle, now!.Aid, lifetime.Token);
            AssertQA(state.Mask is >= 0 and <= 7, "signed read-only reaction metadata parsed");
            var folders = await signed.VideoFoldersAsync(Handle, viewerStatus.User!.Id, now.Aid, lifetime.Token);
            AssertQA(folders.All(f => f.Id > 0), "signed read-only folder membership parsed");
            AssertQA(social == null && BrowserContext.SocialCalls.Count == 0, "no real-account writes in HD probe");
        }
        EndPlayback();
        AssertQA(media == null && web == null && nativeStream == null,"all playback references released");
    }

    async Task MeasureNativePlayback(Process benchProcess, MediaPlaybackSession playback)
    {
        double CpuTime()
        {
            benchProcess.Refresh();
            return benchProcess.TotalProcessorTime.TotalMilliseconds;
        }
        async Task Sample(string name, int count)
        {
            double from = playback.Position.TotalSeconds;
            double cpu = CpuTime(), ws = 0, priv = 0;
            var clock = Stopwatch.StartNew();
            for (int i = 1; i <= count; i++)
            {
                await Task.Delay(Math.Max(1, 500*i - (int)clock.ElapsedMilliseconds));
                benchProcess.Refresh();
                ws += benchProcess.WorkingSet64 / 1048576.0;
                priv += benchProcess.PrivateMemorySize64 / 1048576.0;
            }
            double used = CpuTime() - cpu, elapsed = clock.Elapsed.TotalMilliseconds;
            double to = playback.Position.TotalSeconds;
            LogTest(FormattableString.Invariant($"Perf {name} from={from:F3} to={to:F3} ms={elapsed:F2} cpuMs={used:F3} cpu={used * 100 / elapsed / Environment.ProcessorCount:F4} ws={ws/count:F3} priv={priv/count:F3}"));
            AssertQA(media?.PlaybackSession == playback && web == null && playback.NaturalVideoHeight == 1080 && Math.Abs(to-from-elapsed/1000) < .35, "1080p uninterrupted " + name);
        }
        await Until(() => playback.Position.TotalSeconds >= 4);
        await Sample("closed",16);
        AssertQA(discussion == null && discussionReads == 0, "closed reads=0");
        LogTest($"Primed={nativeStream?.PrimedSegments} coverBytes={decodedCovers.Bytes} budget={DecodedBudget}");
        await Sample("transition", 6);
        await Sample("later", 16);
        if (Environment.GetEnvironmentVariable("BILI_HD_SOAK") == "1")
        {
            for (int i = 1; i <= 5; i++)
                await Sample($"extended{i}", 60);
        }
        AssertQA(discussion == null && discussionReads == 0, "no repeated comment reads");
        AssertQA(social == null && BrowserContext.SocialCalls.Count == 0, "no real-account writes in HD probe");
    }
}
#endif
