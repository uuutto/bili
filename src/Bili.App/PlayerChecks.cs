#if BILI_QA
using System.Diagnostics;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using System.Globalization;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    internal Action<string>? MarkOpen;
}

internal sealed partial class Shell
{
    Stopwatch? openTimer;
    readonly List<string> openingStages = [];
    void MarkOpen(string stage)
    {
        if (openTimer is { IsRunning: true })
        {
            openingStages.Add(stage);
            LogTest($"Open +{openTimer.ElapsedMilliseconds} ms {stage}");
        }
    }

    async Task StartupChecks(string scenario)
    {
        bool single = scenario is "cold-open" or "warm-open" or "press-open";
        bool preheat = scenario is "startup-warm" or "warm-open" or "press-open";
        mutedForCheck = true;
        var clip = new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "启动计时" };
        if (preheat)
        {
            foreground = true;
            var hover = Stopwatch.StartNew();
            if (scenario == "press-open")
            {
                ConsiderPlayer(pageHost, clip, pressed: true);
                await Task.Delay(80);
                LogTest($"Simulated mouse press {hover.ElapsedMilliseconds} ms before click");
            }
            else
            {
                ConsiderPlayer(pageHost, clip);
                await Until(() => standby.PreparedView != null, 7000);
                LogTest($"Prepared blank player in {hover.ElapsedMilliseconds} ms including intentional hover");
            }
        }
        for (int i = 0; i < (single ? 1 : 3); i++)
        {
            LogTest("Pass " + (i + 1));
            openingStages.Clear();
            openTimer = Stopwatch.StartNew();
            OpenItem(clip);
            await Until(() => web?.Visible == true && shownStream || playerWork == null, 35000);
            openTimer.Stop();
            AssertQA(shownStream && web?.Visible == true, "visible video after a card click");
            if (i == 0 && preheat)
                AssertQA(openingStages.Contains("preheated controller"), "uses preheated controller on the first click");
            else if (i == 0)
            {
                int prepare = openingStages.IndexOf("creating controller");
                int details = openingStages.IndexOf("metadata ready");
                AssertQA(prepare >= 0 && prepare < details && details < openingStages.IndexOf("navigation requested"),
                    "controller prepared concurrently, navigation waits for verified metadata");
                int refresh = openingStages.IndexOf("updating details");
                AssertQA(refresh < 0 || openingStages.IndexOf("navigation requested") < refresh,
                    "page request starts before rebuilding resolved details");
            }
            else
                AssertQA(openingStages.Contains("reused public metadata"), "same public video reuses recent details");
            try { await CheckMotion("after timed startup"); }
            finally
            {
                if (single && web != null)
                    LogTest("Document clock ms: " + await web.ProbePlayer("window.__biliProbe?.()"));
                LogTest($"Click clock ms: mode={timing.Mode} controller={timing.Controller} details={timing.Details} nav={timing.Navigation} dom={timing.Dom} frame={timing.Frame} visible={timing.Visible} motion={timing.Motion}");
            }
            clip = now!;
        }
        EndPlayback();
        AssertQA(web == null && playerWork == null, "timed player released");
    }

    static Slider? TimelineIn(DependencyObject parent) => Descendant<Slider>(parent,
        s => AutomationProperties.GetName(s).StartsWith("播放进度", StringComparison.Ordinal));
    async Task DoublePicture()
    {
        var target = miniMode ? (Window)mini! : this;
        var picture = miniMode ? mini!.Surface : screen!;
        if (transport is { } local)
        {
            // A non-input desktop cannot synthesize trusted XAML touch points.
            // Hit-test the real picture and exercise the same routed handlers.
            var taps = local.Taps;
            var point = picture.TransformToVisual(target.Content).TransformPoint(new Windows.Foundation.Point(
                picture.ActualWidth * .42, picture.ActualHeight * .43));
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, target.Content);
            AssertQA(hits.Contains(taps.Surface) && taps.Surface.IsTapEnabled && taps.Surface.IsDoubleTapEnabled,
                "native picture receives both gestures at the tested location");
            taps.Tap();
            await Task.Delay(55);
            taps.DoubleTap();
            await Task.Delay(730);
            return;
        }
        foreach (uint message in new uint[] { 0x200, 0x201, 0x202, 0x203, 0x202 })
        {
            PointerChecks.Send(target, picture, .42, .43, message, message is 0x201 or 0x203 ? 1 : 0);
            await Task.Delay(44);
        }
        await Task.Delay(820);
    }

    async Task PlayerChecks(string scenario)
    {
        mutedForCheck = true;
        bool local = scenario == "full-local", live = scenario == "full-live";
        if (live)
        {
            Navigate(PageId.Live);
            await Until(() => !fetching, 26000);
            OpenItem(List.Items.First(i => i.EmbedAllowed && i.OnAir != false));
        }
        else if (local)
            OpenLocal(SamplePath);
        else
            OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "播放进度测试" });
        await Until(() => shownStream && (web?.SoundReady == true || media != null), 36000);
        if (!local)
            await CheckMotion("before gestures");
        await Task.Delay(1200);
        var host = web;
        var player = media;
        async Task<double> Read(string field) => double.Parse((await host!.ProbePlayer("document.querySelector('video,bwp-video')." + field))!, CultureInfo.InvariantCulture);
        async Task<bool> Paused() => local ? player!.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused :
            await host!.ProbePlayer("document.querySelector('video,bwp-video').paused") == "true";
        async Task<bool> Gesture()
        {
            bool prior = await Paused();
            bool initialFull = IsPlayerFullScreen;
            await DoublePicture();
            for (int i = 0; i < 12 && IsPlayerFullScreen == initialFull; i++)
                await Task.Delay(120);
            bool after = await Paused();
            LogTest($"Double click presenter={(miniMode ? mini!.AppWindow : AppWindow).Presenter.Kind} paused before={prior} after={after}");
            return prior == after;
        }
        await RevealChecks();
        var bar = TimelineIn(CurrentControls);
        LogTest("Timeline present " + (bar != null));
        if (scenario is "timeline" or "timeline-sample")
        {
            // Capture yields to the dispatcher. A media swap can replace the entire popup.
            deck!.KeepOpen = true;
            await Capture("player");
            await Until(() => screenPopup is { IsOpen: true, Child: FrameworkElement root } &&
                TimelineIn(root) is { IsLoaded: true, IsEnabled: true, ActualWidth: > 200, ActualHeight: > 12 }, 3500);
            var active = TimelineIn(CurrentControls);
            LogTest($"Timeline original={bar == active} loaded={active?.IsLoaded} enabled={active?.IsEnabled} size={active?.ActualWidth}x{active?.ActualHeight} revision={host?.MediaRevision}");
            bar = active;
            AssertQA(bar is { IsLoaded: true, IsEnabled: true, ActualWidth: > 200, ActualHeight: > 12 }, "a visible seek slider floats within the picture");
            // Hold the popup during the input sequence as a resting pointer would.
            deck!.KeepOpen = true;
            double duration = await Read("duration");
            AssertQA(Math.Abs(bar!.Maximum - duration) < .3 && Math.Abs(bar.Value - await Read("currentTime")) < .9, "duration and clock come from the active video");
            var range = (IRangeValueProvider)new SliderAutomationPeer(bar);
            AssertQA(!range.IsReadOnly && range.Minimum == 0, "seek slider is accessible");
            double target = Math.Min(50, duration * .5);
            await host!.PlayPauseAsync();
            await Task.Delay(350);
            AssertQA(await Paused(), "paused before seeking");
            var previous = await Read("currentTime");
            var thumb = Descendant<Microsoft.UI.Xaml.Controls.Primitives.Thumb>(bar, t => t.ActualWidth > 0 && t.ActualHeight > 0);
            AssertQA(thumb != null && thumb.IsHitTestVisible, "visible and hit-testable timeline thumb");
            var x = thumb!.TransformToVisual(bar).TransformPoint(default).X;
            timeline!.BeginDrag();
            for (int i = 1; i <= 20; i++)
                range.SetValue(previous + (target - previous) * i / 20);
            await Task.Delay(200);
            AssertQA(Math.Abs((await Read("currentTime")) - previous) < .3 &&
                thumb.TransformToVisual(bar).TransformPoint(default).X > x + 15, "drag previews time and moves the thumb without seeking early");
            timeline.EndDrag();
            await Task.Delay(870);
            var at = await Read("currentTime");
            LogTest($"Seek to {target:F1} reported {at:F2}");
            AssertQA(Math.Abs(at - target) < .6 && await Paused(), "seeking sets the real media time and preserves pause");
            await host.ProbePlayer("document.querySelector('video,bwp-video').currentTime=8");
            await Task.Delay(550);
            AssertQA(Math.Abs(bar.Value - 8) < .6, "site seeks synchronize back to the desktop");
            AssertQA(HandlePlayerKey(VirtualKey.Right), "right arrow accepted");
            await Task.Delay(650);
            AssertQA(Math.Abs(await Read("currentTime") - 13) < .6, "right arrow advances by five seconds");
            AssertQA(HandlePlayerKey(VirtualKey.Left), "left arrow accepted");
            await Task.Delay(650);
            AssertQA(Math.Abs(await Read("currentTime") - 8) < .6, "left arrow rewinds by five seconds");
            await host.PlayPauseAsync();
            await CheckMotion("after seeking");
            SetPreference(prefs with
            {
                Brightness = Brightness.Dark,
                Palette = "iris"
            }, true);
            await RevealChecks();
            await Capture("dark-timeline", CurrentControls);
            deck!.KeepOpen = false;
            ToggleTheater();
            await Task.Delay(520);
            AssertQA(TimelineIn(CurrentControls) is { IsEnabled: true, ActualWidth: > 300 }, "timeline available in focus mode");
            await Capture("focus");
            AssertQA(TimelineIn(CurrentControls)?.Foreground is SolidColorBrush ink && ink.Color.Equals(VideoAccent.Color) && VideoAccent.Color.Equals(Rgb("C3ACFF")), "the dark playback bar uses the active palette");
            Back();
            ToggleMini();
            mini!.ChangePin(mini.PinOn);
            await Task.Delay(340);
            await RevealChecks();
            var small = TimelineIn(CurrentControls);
            AssertQA(small is { IsEnabled: true, ActualWidth: > 50 }, "mini player has a working timeline");
            ((IRangeValueProvider)new SliderAutomationPeer(small!)).SetValue(target);
            await Task.Delay(700);
            AssertQA(Math.Abs(await Read("currentTime") - target) < 2, "mini seeks the same player");
            RestoreMain();
            await Task.Delay(500);
            AssertQA(Math.Abs(TimelineIn(CurrentControls)!.Value - await Read("currentTime")) < 1 && web == host, "main timeline follows mini seek");
            AppWindow.Resize(new SizeInt32((int)(570 * Scale), (int)(470 * Scale)));
            await Task.Delay(450);
            await Capture("narrow");
            AssertQA(TimelineIn(CurrentControls) is { IsEnabled: true, ActualWidth: > 150 }, "timeline reachable at narrow widths");
            return;
        }
        if (live)
            AssertQA(bar == null, "no false seek range on a live stream");
        var was = AppWindow.Size;
        bool unchanged = await Gesture();
        AssertQA(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen, "picture double click enters system full screen");
        AssertQA(unchanged, "entering fullscreen preserves playback state");
        AssertQA(Math.Abs(screen!.ActualHeight - root.ActualHeight) < 2 && Math.Abs(screen.ActualWidth - root.ActualWidth) < 2, "fullscreen covers the entire client area");
        await Capture("fullscreen");
        if (!local)
            await CheckVideoPicture(this, screen, "fullscreen");
        if (!live && !local)
        {
            LogTest($"Overlay at entry open={screenPopup?.IsOpen} width={timeline?.View.ActualWidth} loaded={timeline?.View.IsLoaded}");
            await Until(() => screenPopup?.IsOpen == false, 5200);
            await host!.ProbePlayer("window.__testMove = []; document.addEventListener('pointermove',e=>window.__testMove.push([e.isTrusted,e.clientY,innerHeight]),true);");
            PointerChecks.Send(this, screen, .53, .82, 0x200);
            await Task.Delay(750);
            LogTest("Overlay pointer sample " + await host.ProbePlayer("[window.__testMove.slice(0,4),typeof window.__biliDesktop?.screenMode, [...document.querySelectorAll('.bili-mini-mask, .bili-mini-login, [role=dialog][aria-modal=true]')].some(e=>e.getClientRects().length && getComputedStyle(e).visibility!=='hidden')]"));
            LogTest($"Overlay after movement open={screenPopup?.IsOpen} width={timeline?.View.ActualWidth} loaded={timeline?.View.IsLoaded}");
            var overlay = screenPopup?.Child is FrameworkElement view && screenPopup.IsOpen ? TimelineIn(view) : null;
            AssertQA(overlay is { IsEnabled: true, IsLoaded: true, ActualWidth: > 180 }, "fullscreen timeline appears on lower picture movement without shrinking the video");
            // Autohide and pointer wake were exercised above. Keep this one
            // popup mounted while RenderTargetBitmap reads its own visual tree.
            screenIdle!.Stop();
            try
            {
                await Capture("screen-controls", (FrameworkElement)screenPopup!.Child);
            }
            finally { screenIdle.Start(); }
            double goal = Math.Min(31, await Read("duration") * .43);
            const string probe = """
                (()=>{const v=document.querySelector('#bilibili-player video,#bilibili-player bwp-video');
                    return [v?.currentTime,v?.duration,v?.seeking,v?.paused,v?.readyState,
                        [...document.querySelectorAll('.bili-mini-mask, .bili-mini-login, [role=dialog][aria-modal=true]')].some(e=>e.getClientRects().length && getComputedStyle(e).visibility!=='hidden')]})()
                """;
            LogTest($"Full seek target {goal:F2} native {overlay!.Value:F2}/{overlay.Maximum:F2} before " + await host.ProbePlayer(probe));
            ((IRangeValueProvider)new SliderAutomationPeer(overlay)).SetValue(goal);
            for (int i = 0; i < 9; i++)
            {
                await Task.Delay(220);
                var current = await Read("currentTime");
                if (i == 0 || i == 4 || Math.Abs(goal - current) < 2.5)
                    LogTest($"Full seek sample {i} native={overlay.Value:F2} " + await host.ProbePlayer(probe));
                if (Math.Abs(goal - current) < 2.5 && overlay.IsEnabled && Math.Abs(overlay.Value - goal) < 2.5)
                    break;
            }
            AssertQA(Math.Abs(goal - await Read("currentTime")) < 2.5, "fullscreen timeline seeks the same video");
            AssertQA(overlay.IsEnabled && Math.Abs(overlay.Value - goal) < 2.5, "fullscreen clock keeps the requested position while loading");
            await CheckMotion("after fullscreen seek");
        }
        AssertQA(await Gesture() && !FullView, "double click again restores without pausing");
        AssertQA(AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped && Math.Abs(was.Width - AppWindow.Size.Width) <= 2 && Math.Abs(was.Height - AppWindow.Size.Height) <= 2, "window dimensions restored");
        AssertQA(web == host && media == player, "no reload on fullscreen round trip");
        if (!live)
        {
            if (local)
                player!.Pause();
            else
                await host!.PlayPauseAsync();
            await Task.Delay(450);
            AssertQA(await Paused(), "ready to test paused double click");
            AssertQA(await Gesture() && AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen, "paused double click keeps the pause");
            Back();
            await Task.Delay(400);
            AssertQA(!FullView && OnWatch && await Paused(), "Escape returns to the same paused video");
        }
        if (live)
            ToggleMinimal();
        else
            ToggleTheater();
        await Task.Delay(550);
        AssertQA(await Gesture() && AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen, "fullscreen from focus or minimal layout");
        Back();
        await Task.Delay(520);
        AssertQA(AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped && (live ? minimal : theater), "Escape restores prior layout");
        Back();
        ToggleMini();
        await Task.Delay(640);
        var miniSize = mini!.AppWindow.Size;
        AssertQA(await Gesture() && mini.FullScreen, "floating picture also enters fullscreen");
        if (!live && !local)
        {
            await Until(() => screenPopup?.IsOpen == true && screenPopup.Child is FrameworkElement surface && surface.IsLoaded, 1800);
            var strip = TimelineIn((FrameworkElement)screenPopup!.Child);
            AssertQA(strip is { IsEnabled: true, ActualWidth: > 200 } && strip.XamlRoot == mini.Content.XamlRoot, "fullscreen from a floating window has its own active timeline");
        }
        AssertQA(await Gesture() && !mini.FullScreen && mini.IsTopmost && mini.AppWindow.Size.Width == miniSize.Width, "leaving fullscreen restores the pinned floating window");
        RestoreMain();
        AssertQA(HandlePlayerKey(VirtualKey.F11) && windowFull, "F11 enters system full screen");
        EndPlayback();
        await Task.Delay(450);
        AssertQA(!IsPlayerFullScreen && AppWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped && !OnWatch && screenPopup == null, "closing playback leaves no fullscreen surface or overlay");
    }
}
#endif
