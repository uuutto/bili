#if BILI_QA
using System.Globalization;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    static bool UsingOfflinePlayer => Environment.GetEnvironmentVariable("BILI_TEST_CASE") is
        "discussion" or "native-fallback" or "opening-sample" or "favorites" or "chapter" or "later-auto" or "watch-list" or "mini-size" or "watch-resume" or "autonext" or "hotkeys" or "actions" or "barlayout" or "smart" or "budget" or "warm" or "firstpaint-sample" or "wake-sample" or "state-bridge" or "quality-memory" or "continuity" or "queue" or "bar" or "gestures" or "modes" or "reopen" or "during-dialog" or "focus-loss" or "positions" or "replay" or "guard" or "replace";
    static readonly Item FixtureVideo = new()
    {
        Kind = MediaKind.Video, Aid = 117762567444648, Id = "BV11pCEzHEA2", Title = "晨湖 · 片段", Author = "本机演示",
        Duration = 20, Parts = [new(1, 1, "薄雾", 20), new(2, 2, "晨光", 20)]
    };
    async Task<WebSurface> FixtureStart(int part = 1, int? at = null)
    {
        mutedForCheck = true;
        OpenItem(FixtureVideo.AtPage(part), at);
        await Until(() => shownStream && web is { Visible: true, SoundReady: true, Duration: > 5 }, 12000);
        return web!;
    }
    static async Task<double> FixtureRead(WebSurface h, string property) =>
        double.Parse((await h.ProbePlayer("document.querySelector('video')." + property))!, CultureInfo.InvariantCulture);
    FrameworkElement CurrentControls => (FrameworkElement)screenPopup!.Child;
    async Task RevealChecks(bool volume = false)
    {
        ShowScreenControls();
        await Until(() => screenPopup?.IsOpen == true && screenPopup.Child is FrameworkElement { IsLoaded: true, ActualWidth: > 50 }, 3500);
        if (volume)
            deck!.ExpandVolume(true);
        await Task.Delay(180);
    }
    void CheckSliderAlignment(string name)
    {
        var bar = TimelineIn(CurrentControls)!;
        var thumb = Descendant<Microsoft.UI.Xaml.Controls.Primitives.Thumb>(bar, t => t.ActualHeight > 0)!;
        var y = thumb.TransformToVisual(timeline!.View).TransformPoint(new Windows.Foundation.Point(0, thumb.ActualHeight / 2)).Y;
        LogTest($"Slider {name} center={y:F1} viewHeight={timeline.View.ActualHeight:F1} thumb={thumb.ActualHeight:F1}");
        AssertQA(Math.Abs(y - timeline.View.ActualHeight / 2) <= 1 && y + thumb.ActualHeight / 2 <= timeline.View.ActualHeight + .5,
            $"buffer, progress and thumb align on {name}");
    }

    async Task LiveModeChecks()
    {
        mutedForCheck = true;
        Navigate(PageId.Live);
        await Until(() => !fetching, 25000);
        OpenItem(List.Items.First(x => x.EmbedAllowed && x.OnAir != false));
        await Until(() => shownStream && web?.SoundReady == true, 35000);
        await CheckMotion("live controls");
        var h = web!;
        PointerChecks.Send(this, screen!, .46, .72, 0x200);
        await Task.Delay(620);
        const string watchSettings = """
            window.__modeCheck=[];
            chrome.webview.addEventListener('message',e=>{
              if (/^(?:danmaku-(?:on|off)|quality-(?:low|normal))$/.test(e.data)) window.__modeCheck.push(e.data);
            });
            """;
        await h.View!.ExecuteScriptAsync(watchSettings);
        await RevealChecks();
        AssertQA(timeline == null && deck!.Rate.Visibility == Visibility.Collapsed, "live controls omit duration and speed");
        var options = await h.QualitiesAsync();
        LogTest("Live offered numeric qualities " + string.Join(",", options.Select(o => o.Value)));
        AssertQA(options.Any(o => o.Selected) && deck!.Quality.Visibility == Visibility.Visible, "live quality is exposed from room candidates");
        AssertQA(await h.SelectQualityAsync(99999) == QualitySelection.Unavailable, "unoffered live quality is rejected");
        await ShowNativeSiteControls(true);
        AssertQA(await h.ProbePlayer("!!document.getElementById('bili-desktop-controls')") == "false", "station live controls can be restored");
        await ShowNativeSiteControls(false);
        AssertQA(await h.ProbePlayer("!!document.getElementById('bili-desktop-controls')") == "true", "desktop live controls avoid a second toolbar");
        ToggleMinimal();
        await CheckMotion("minimal live");
        await RevealChecks();
        await Capture("minimal-bar", CurrentControls);
        LogTest("Minimal playback " + await h.StateAsync());
        ToggleMini();
        await CheckMotion("mini live");
        RestoreMain();
        ToggleMinimal();
        await Task.Delay(300);
        string sent = await h.View.ExecuteScriptAsync("window.__modeCheck.join(',')");
        LogTest("Requested live transitions " + sent);
        AssertQA(sent.Contains("danmaku-off,quality-low") && sent.EndsWith("danmaku-on,quality-normal\""), "live economy and comments restore together");
        AssertQA(!minimal && !miniMode && web == h, "normal live mode returns without a page load");
        prefs = prefs with { BackgroundLive = true, SmartMini = false };
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        await h.View.ExecuteScriptAsync("window.__modeCheck.length=0");
        presenter.Minimize();
        await Until(() => liveDelay != null);
        AssertQA(!hiddenEconomy, "a brief minimize does not switch quality");
        presenter.Restore();
        await Until(() => liveDelay == null);
        presenter.Minimize();
        await Until(() => hiddenEconomy, 8000);
        await Task.Delay(220);
        AssertQA((await h.View.ExecuteScriptAsync("window.__modeCheck.join(',')")).Contains("quality-low"), "hidden live requests low quality");
        presenter.Restore();
        await Until(() => !hiddenEconomy && !minimized);
        await Task.Delay(300);
        AssertQA((await h.View.ExecuteScriptAsync("window.__modeCheck.join(',')")).EndsWith("danmaku-on,quality-normal\""), "restoring player ends background policy");
        EndPlayback();
    }

    async Task QualityMemoryChecks()
    {
        prefs = prefs with { Performance = PerformanceMode.Economy, PreferredQuality = -1 };
        var h = await FixtureStart();
        await Task.Delay(1450);
        LogTest("Initial choices " + await h.ProbePlayer("window.changed"));
        AssertQA(await h.ProbePlayer("window.changed.join(',')") == "\"64\"", "highest mode uses the highest unrestricted menu option once");
        AssertQA(qualityText.StartsWith("720", StringComparison.Ordinal), "actual selection reflected by dock");
        await ToggleComments();
        AssertQA(await h.ProbePlayer("document.querySelector('.bpx-player-dm-switch input').checked") == "true", "explicit comments work even when economy starts quiet");
        ToggleMini();
        await Task.Delay(1250);
        AssertQA(await h.ProbePlayer("window.changed.join(',')") == "\"64,16\"", "economy requests temporary low quality in mini");
        RestoreMain();
        await Task.Delay(1450);
        AssertQA(await h.ProbePlayer("window.changed.join(',')") == "\"64,16,64\"" && prefs.PreferredQuality == -1, "leaving small window restores prior quality");
        await RevealChecks();
        InvokeButton(deck!.Quality);
        await Until(() => qualityFlyout != null);
        var manual = ((StackPanel)qualityFlyout!.Content).Children.OfType<Button>().First(b => AutomationProperties.GetName(b).StartsWith("360P", StringComparison.Ordinal));
        InvokeButton(manual);
        await Task.Delay(750);
        AssertQA(db.LoadPreferences().PreferredQuality == 16, "manual quality is remembered");
        EndPlayback();
        var again = await FixtureStart();
        await Task.Delay(900);
        AssertQA(await again.ProbePlayer("window.changed.join(',')") == "\"16\"", "remembered manual quality is requested on the next open");
        EndPlayback();
    }

    void CheckVolumePath(string mode)
    {
        var sound = deck!.Sound;
        var slider = deck.Volume;
        var group = (StackPanel)slider.Parent;
        double end = sound.TransformToVisual(group).TransformPoint(default).X + sound.ActualWidth;
        double start = slider.TransformToVisual(group).TransformPoint(default).X;
        LogTest($"Volume path {mode} end={end:F2} start={start:F2} background={group.Background != null}");
        AssertQA(slider.IsEnabled && slider.ActualWidth > 50 && group.Background != null &&
            sound.Parent == group && start >= end - 1 && start <= end + 2, "continuous hit target from speaker to slider in " + mode);
    }

    async Task BarChecks()
    {
        var h = await FixtureStart();
        await CheckMotion("dock");
        await RevealChecks();
        var slider = TimelineIn(CurrentControls);
        AssertQA(slider is { IsEnabled: true, ActualWidth: > 210 } && deck!.Root.XamlRoot == screen!.XamlRoot, "floating timeline and picture share the window");
        AssertQA(webVolume!.Visibility == Visibility.Collapsed, "volume control starts folded");
        AssertQA(deck!.Play.IsEnabled && deck.Next.IsEnabled && deck.Rate.Visibility == Visibility.Visible &&
            deck.Sound.IsEnabled && deck.Full.IsEnabled, "one surface provides playback, next, rate, volume and fullscreen");
        AssertQA(timeline!.BufferedFraction > .5, "buffer is visible on the progress line");
        timeline.PreviewAt(.55);
        AssertQA(timeline.PreviewText.StartsWith("00:11", StringComparison.Ordinal), "hover previews an independent timestamp");
        AssertQA(h.Position < 9, "hover does not seek");
        await Capture("dock", CurrentControls);
        CheckSliderAlignment("main");
        timeline.ClearPreview();
        await RevealChecks(true);
        AssertQA(webVolume!.ActualWidth > 60, "hover expands the volume slider");
        CheckVolumePath("main");
        await Capture("volume", CurrentControls);
        deck.VolumeHover(true);
        deck.VolumeHover(false);
        await Task.Delay(100);
        AssertQA(webVolume!.Visibility == Visibility.Visible, "crossing the speaker edge keeps the slider visible");
        deck.VolumeHover(true);
        deck.BeginVolumeDrag(1);
        deck.EndVolumeDrag(2, false, false);
        deck.VolumeHover(false);
        webVolume.Value = 41;
        await Task.Delay(2700);
        AssertQA(deck.Engaged && screenPopup?.IsOpen == true && webVolume.Visibility == Visibility.Visible && h.Level == 41,
            "slider and toolbar stay open while dragging outside beyond idle timeout");
        webVolume.Value = 67;
        deck.EndVolumeDrag(1, false, false);
        await Until(() => h.Level == 67 && webVolume.Visibility == Visibility.Collapsed, 1800);
        AssertQA(!deck.Engaged, "release commits final volume and exits drag");
        deck.VolumeHover(true);
        deck.BeginVolumeDrag(3);
        deck.EndVolumeDrag(3, true, true);
        AssertQA(deck.Engaged && webVolume.Visibility == Visibility.Visible, "release over slider preserves hover");
        deck.BeginVolumeDrag(4);
        deck.CancelVolumeDrag(4);
        AssertQA(!deck.Engaged && webVolume.Visibility == Visibility.Collapsed, "cancel clears capture, hover and bar engagement");
        await Until(() => screenPopup?.IsOpen == false, 5000);
        AssertQA(progressLine is { ActualHeight: > 0 and <= 3, ActualWidth: > 200 }, "idle leaves a thin progress indicator");
        PointerChecks.Send(this, screen!, .42, .38, 0x200);
        await Until(() => screenPopup?.IsOpen == true, 3000);
        AssertQA(web == h, "pointer wakes controls without reloading");
        ToggleMini();
        await Task.Delay(360);
        LogTest($"Mini ready root={mini?.Surface.XamlRoot != null} popup={screenPopup?.XamlRoot != null} visible={screenPopup?.IsOpen}");
        AssertQA(screenPopup?.IsOpen == true && screenPopup.XamlRoot == mini?.Surface.XamlRoot, "mini controls attach once the new root is loaded");
        await RevealChecks(true);
        AssertQA(deck!.Root.XamlRoot == mini!.Surface.XamlRoot && CurrentControls.ActualWidth <= mini.Surface.ActualWidth + 1, "mini shares controls fitted to the floating window");
        CheckVolumePath("mini");
        await Capture("mini-bar", CurrentControls);
        CheckSliderAlignment("mini");
        deck.ResetVolume();
        mini.AppWindow.Resize(new SizeInt32((int)(286 * mini.Scale), (int)(194 * mini.Scale)));
        await Task.Delay(340);
        double speakerLeft = deck.Sound.TransformToVisual(deck.Root).TransformPoint(default).X;
        deck.VolumeHover(true);
        await Task.Delay(210);
        CheckVolumePath("narrow mini");
        AssertQA(deck.Root.ActualWidth is > 244 and < 310 && deck.Next.Visibility == Visibility.Visible &&
            Math.Abs(deck.Sound.TransformToVisual(deck.Root).TransformPoint(default).X - speakerLeft) < 1,
            "speaker remains under the pointer when the narrow slider expands");
        deck.VolumeHover(false);
        RestoreMain();
        await Task.Delay(300);
        await RevealChecks();
        await ShowNativeSiteControls(true);
        AssertQA(screenPopup?.IsOpen == false && web == h, "station controls available on request");
        await ShowNativeSiteControls(false);
        await RevealChecks();
        AssertQA(web == h && h.Visible, "return to native controls without opening a page");
        EndPlayback();
        OpenLocal(SamplePath);
        await Until(() => media != null && shownStream);
        await RevealChecks();
        AssertQA(TimelineIn(CurrentControls) != null && deck!.Rate.IsEnabled && deck.Quality.Visibility == Visibility.Collapsed, "local video uses the shared bar without a web quality button");
        await Capture("native-bar", CurrentControls);
        EndPlayback();
        AssertQA(screenPopup == null && deck == null && progressLine == null, "closing releases transient controls");
    }

    async Task GestureChecks()
    {
        prefs = prefs with { EdgeSeek = true, Speed = 1.25 };
        var h = await FixtureStart();
        await CheckMotion("hold");
        BeginSpace();
        await Task.Delay(630);
        AssertQA(await FixtureRead(h, "playbackRate") == 2 && prefs.Speed == 1.25, "hold temporarily doubles speed without changing preference");
        EndSpace();
        await Task.Delay(200);
        AssertQA(await FixtureRead(h, "playbackRate") == 1.25 && !h.Paused, "release restores speed without a pause");
        BeginSpace();
        EndSpace();
        await Until(() => h.Paused);
        AssertQA(true, "a short press still toggles pause");
        await h.SeekAsync(4);
        await Task.Delay(280);
        async Task Edge(double x)
        {
            foreach (uint msg in new uint[] { 0x200,0x201,0x202,0x203,0x202 })
            {
                PointerChecks.Send(this, screen!, x, .44, msg, msg is 0x201 or 0x203 ? 1 : 0);
                await Task.Delay(45);
            }
            await Task.Delay(520);
        }
        await Edge(.83);
        AssertQA(h.Position is > 13.5 and < 14.5 && h.Paused && !windowFull, "right double click seeks ten seconds without changing pause");
        await Edge(.17);
        AssertQA(h.Position is > 3.5 and < 4.5 && h.Paused && !windowFull, "left double click seeks back ten seconds");
        await Edge(.5);
        AssertQA(windowFull && h.Paused, "center double click still fills the screen");
        ToggleFullScreen();
        await ApplyRate(1.5);
        AssertQA(await FixtureRead(h, "playbackRate") == 1.5 && db.LoadPreferences().Speed == 1.5, "chosen playback rate remembered");
        await h.SetLevelAsync(56);
        await Until(() => h.Level == 56);
        EndPlayback();
        LogTest("Saved level after immediate exit " + db.LoadPreferences().Volume);
        AssertQA(db.LoadPreferences().Volume == 56, "last audible volume persists");
        OpenLocal(SamplePath);
        await Until(() => media?.PlaybackSession.Position.TotalSeconds > .4);
        BeginSpace();
        await Task.Delay(570);
        AssertQA(media!.PlaybackSession.PlaybackRate == 2, "native long press works");
        CancelSpace();
        await Task.Delay(240);
        AssertQA(media.PlaybackSession.PlaybackRate == 1.5 && prefs.Speed == 1.5, "focus loss cancels speed override");
        media.Pause();
        transport!.Seek(3);
        await Task.Delay(260);
        transport.Taps.DoubleTap(.9);
        await Task.Delay(350);
        AssertQA(Math.Abs(media.PlaybackSession.Position.TotalSeconds - 13) < .5 && !windowFull, "native edge gesture seeks ten seconds");
        EndPlayback();
    }

    async Task ContinuityChecks()
    {
        mutedForCheck = true;
        var empty = FixtureVideo with { Id = "BV0000000000" };
        OpenItem(empty);
        await Until(() => web?.View != null);
        await Task.Delay(550);
        AssertQA(!db.Contains(PageId.History, empty), "a stalled document never enters history");
        EndPlayback();
        var h = await FixtureStart();
        await CheckMotion("history fixture");
        AssertQA(db.Contains(PageId.History, FixtureVideo), "motion records one history entry");
        await h.PlayPauseAsync();
        await h.SeekAsync(8.3);
        await Until(() => h.Position > 8);
        var from = RetryPosition();
        AssertQA(from == 8, "login reload starts from the current paused position");
        EndPlayback();
        AssertQA(db.Position(FixtureVideo) == 8 && db.Position(FixtureVideo.AtPage(2)) == 0, "web position persisted per part");
        var resumed = await FixtureStart();
        AssertQA(resumed.View!.Source.Contains("t=8", StringComparison.Ordinal), "web restart carries saved time");
        await Until(() => resumed.Position >= 8);
        EndPlayback();
        var explicitTime = await FixtureStart(1, 4);
        AssertQA(explicitTime.View!.Source.Contains("t=4", StringComparison.Ordinal), "explicit link time wins over local history");
        EndPlayback();
        var part = await FixtureStart(2);
        AssertQA(!part.View!.Source.Contains("t=", StringComparison.Ordinal), "different part starts from its own clock");
        await CheckMotion("second part");
        await part.SeekAsync(11.4);
        await Until(() => part.Position > 11);
        EndPlayback();
        var saved = db.Position(FixtureVideo.AtPage(2));
        AssertQA(saved >= 11 && db.Position(FixtureVideo) is >= 4 and < 10, "part switch keeps both clocks");
        Navigate(PageId.History);
        await Task.Delay(450);
        var strip = Descendant<FrameworkElement>(root, e => AutomationProperties.GetName(e).StartsWith("观看进度", StringComparison.Ordinal));
        AssertQA(strip is { ActualWidth: > 40 }, "history card displays progress");
        await Capture("history");
        prefs = prefs with { StoreHistory = false };
        var off = await FixtureStart(2);
        await CheckMotion("private fixture");
        AssertQA(!off.View!.Source.Contains("t=", StringComparison.Ordinal), "history off disables local resume");
        EndPlayback();
        AssertQA(db.Position(FixtureVideo.AtPage(2)) == saved, "history off does not update the clock");
        prefs = prefs with { StoreHistory = true, Volume = 37, Speed = 1.25 };
        var file = Item.Local(SamplePath);
        OpenItem(file);
        await Until(() => db.Contains(PageId.History, file));
        AssertQA(media != null && Math.Abs(media.Volume - .37) < .01 && Math.Abs(media.PlaybackSession.PlaybackRate - 1.25) < .01, "native playback shares rate and volume");
        media!.Pause();
        transport!.Seek(8);
        await Task.Delay(450);
        EndPlayback();
        OpenItem(file);
        await Until(() => media?.PlaybackSession.Position.TotalSeconds >= 8, 4000);
        AssertQA(media!.PlaybackSession.Position.TotalSeconds < 10, "native restart uses saved position");
        EndPlayback();
    }

    async Task QueueChecks()
    {
        mutedForCheck = true;
        var file = Item.Local(SamplePath);
        var second = FixtureVideo.AtPage(2);
        QueueVideo(file, false);
        QueueVideo(second, true);
        AssertQA(playQueue.Count == 2 && playQueue.Items[0] == second && queueEntry.Visibility == Visibility.Visible, "queue button and insert next");
        var dialog = ShowQueue();
        await Until(() => currentDialog?.IsLoaded == true);
        await Task.Delay(400);
        var list = Descendant<ListView>(currentDialog!, v => v.CanReorderItems);
        AssertQA(list is { CanDragItems: true, AllowDrop: true } && list.Items.Count == 2, "interactive queue supports drag and drop");
        await Capture("queue", currentDialog);
        static bool QueueContents(Grid row) => row.Children.Count == 4 && row.Tag is Item item &&
            Descendant<TextBlock>(row, t => t.Text == item.Title && t.ActualWidth > 0) != null;
        foreach (Grid row in list!.Items.OfType<Grid>())
            LogTest($"Queue row controls={row.Children.Count} loaded={row.IsLoaded} size={row.ActualWidth:F1}x{row.ActualHeight:F1}");
        AssertQA(list.Items.OfType<Grid>().All(QueueContents), "selected and unselected queue rows both display titles");
        var promote = Descendant<Button>(list!, b => b.IsEnabled && AutomationProperties.GetName(b) == "移到最前");
        AssertQA(promote != null, "queue is also keyboard reorderable");
        InvokeButton(promote!);
        await Until(() => playQueue.Items[0] == file);
        currentDialog!.Hide();
        await dialog;
        AssertQA(playQueue.Items[1] == second, "queue order survives dismiss");
        var h = await FixtureStart();
        await CheckMotion("queue fixture");
        await h.SeekAsync(19.45);
        await Until(() => media != null && shownStream, 8000);
        AssertQA(now?.PartKey == file.PartKey && playQueue.Count == 1 && h.View == null, "end advances to queued local file before another part");
        AssertQA(db.Position(FixtureVideo) == 0 && db.Watched(FixtureVideo) == 20, "finished video marked watched and restartable");
        ToggleMini();
        var floating = mini;
        transport!.Seek(19.25);
        await Until(() => web?.Visible == true && shownStream, 9000);
        AssertQA(miniMode && mini == floating && now?.PartKey == second.PartKey && playQueue.Count == 0, "native completion advances in the same pinned mini window");
        await CheckMotion("mini after queue transition");
        RestoreMain();
        EndPlayback();
        prefs = prefs with { AutoParts = true };
        var parts = await FixtureStart();
        await CheckMotion("part one");
        ToggleFullScreen();
        await parts.SeekAsync(19.5);
        await Until(() => now?.Page == 2 && shownStream && web != parts, 8500);
        AssertQA(IsPlayerFullScreen && web!.Visible, "automatic next part preserves fullscreen");
        EndPlayback();
        prefs = prefs with { AutoParts = false };
        var manual = await FixtureStart();
        await CheckMotion("manual part");
        await manual.SeekAsync(19.4);
        await Task.Delay(1800);
        AssertQA(now?.Page == 1 && web == manual, "disabled part advance stays on the same video");
        ToggleMini();
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.Minimize();
        for (int i = 0; i < 180; i++)
            playQueue.Put(FixtureVideo with { Id = "BV" + i.ToString("D10", CultureInfo.InvariantCulture) });
        var large = ShowQueue();
        await Until(() => currentDialog?.IsLoaded == true);
        await Task.Delay(460);
        var longList = Descendant<ListView>(currentDialog!, v => v.CanReorderItems)!;
        int realized = longList.Items.OfType<Grid>().Count(g => g.Children.Count != 0);
        LogTest($"Realized queue rows {realized} of {longList.Items.Count}");
        AssertQA(realized is > 0 and < 45 && longList.Items.Count == 180, "large queue only constructs visible row controls");
        var bottom = (Grid)longList.Items[179];
        longList.ScrollIntoView(bottom);
        await Until(() => QueueContents(bottom));
        await Task.Delay(450);
        LogTest($"At queue end loaded={bottom.IsLoaded} realized={longList.Items.OfType<Grid>().Count(g => g.Children.Count > 0)}");
        var top = (Grid)longList.Items[0];
        longList.ScrollIntoView(top);
        await Until(() => QueueContents(top));
        await Task.Delay(570);
        LogTest($"At queue start top={top.IsLoaded} bottom={bottom.IsLoaded} realized={longList.Items.OfType<Grid>().Count(g => g.Children.Count > 0)}");
        AssertQA(!bottom.IsLoaded && top.IsLoaded && longList.Items.OfType<Grid>().Count(g => g.Children.Count > 0) < 60,
            "scrolling the queue realizes and recycles titled rows");
        AssertQA(presenter.State != OverlappedPresenterState.Minimized && miniMode && web == manual, "queue opened from mini is visible and keeps playback");
        currentDialog!.Hide();
        await large;
        playQueue.Clear();
        EndPlayback();
    }

    async Task BridgeChecks()
    {
        prefs = prefs with { Volume = 64, Speed = 1.5 };
        var h = await FixtureStart();
        await CheckMotion("fixture rate");
        AssertQA(Math.Abs(await FixtureRead(h, "volume") - .64) < .01 && h.IsQuiet, "remembered level is installed without unmuting");
        AssertQA(await FixtureRead(h, "playbackRate") == 1.5, "remembered speed is installed");
        AssertQA(h.Buffered > 1 && h.Buffered <= h.Duration + .01, "buffered time belongs to the active media");
        AssertQA(await h.SetSpeedAsync(2, true) && await FixtureRead(h, "playbackRate") == 2, "temporary speed applied");
        AssertQA(!await h.SetSpeedAsync(12) && await FixtureRead(h, "playbackRate") == 2, "invalid speed is rejected");
        AssertQA(await h.SetSpeedAsync(1.5) && await FixtureRead(h, "playbackRate") == 1.5, "normal speed restored");
        await RevealChecks(true);
        deck!.KeepOpen = true;
        var button = soundButton!;
        int received = 0;
        button.Click += (_, _) => received++;
        for (int i = 1; i <= 12; i++)
        {
            bool quiet = i % 2 == 0;
            InvokeButton(button);
            await Until(() => received == i && h.IsQuiet == quiet && h.Level == (quiet ? 0 : 64), 3000);
            AssertQA(await h.ProbePlayer("document.querySelector('video').muted") == (quiet ? "true" : "false") &&
                Math.Abs(await FixtureRead(h, "volume") - .64) < .01 &&
                AutomationProperties.GetName(button).StartsWith(quiet ? "取消静音" : "静音", StringComparison.Ordinal),
                $"mute click {i} keeps button, volume and media in sync");
        }
        for (int i = 0; i < 7; i++)
        {
            InvokeButton(button);
            await Task.Delay(45);
        }
        await Until(() => received == 19 && !h.IsQuiet && h.Level == 64, 3000);
        await Task.Delay(330);
        AssertQA(received == 19 && !h.IsQuiet && h.Level == 64 && await h.ProbePlayer("document.querySelector('video').muted") == "false",
            "rapid odd click sequence delivers every click and keeps the former volume");
        deck.KeepOpen = false;
        var last = h.Buffered;
        await h.ProbePlayer("window.chrome.webview.postMessage('timeline:123:10000:777777777')");
        await Task.Delay(200);
        AssertQA(h.Buffered == last, "out of range buffered time ignored");
        EndPlayback();
        AssertQA(h.View == null, "test player released");
    }
}
#endif
