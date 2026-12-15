#if BILI_QA
using System.Diagnostics;
namespace Bili.Desktop;

internal sealed partial class Shell
{
    int posterTransitions;
    async Task ModeChecks()
    {
        mutedForCheck = true;
        Navigate(PageId.Settings);
        await Task.Delay(270);
        T Control<T>(string name) where T : FrameworkElement =>
            Descendant<T>(pageHost, c => AutomationProperties.GetName(c) == name)
            ?? throw new InvalidOperationException("Missing control " + name);
        async Task Choose(string mode)
        {
            InvokeButton(Control<Button>(mode));
            await Task.Delay(280);
        }
        AssertQA(prefs.Performance == PerformanceMode.Balanced && refreshTimer?.IsEnabled != true, "balanced starts without periodic requests");
        await Choose("节能");
        AssertQA(db.LoadPreferences().Performance == PerformanceMode.Economy && FadeDuration == 0, "economy persists and suppresses animation");
        var scroller = ((Grid)pageHost.Child).Children.OfType<ScrollViewer>().Single();
        scroller.ChangeView(null, 505, null, true);
        await Capture("performance");
        Control<ToggleSwitch>("极简模式节能").IsOn = false;
        Control<ToggleSwitch>("自动续播").IsOn = false;
        Control<ToggleSwitch>("左右双击快进快退").IsOn = true;
        Control<ToggleSwitch>("长按空格加速").IsOn = false;
        Control<ToggleSwitch>("分 P 连播").IsOn = false;
        Control<ComboBox>("默认倍速").SelectedItem = "1.5×";
        Control<ComboBox>("默认清晰度").SelectedItem = "最高可用";
        await Task.Delay(200);
        var p = db.LoadPreferences();
        AssertQA(!p.MinimalEconomy && !p.ResumePlayback && p.EdgeSeek && !p.HoldSpeed && !p.AutoParts &&
            p.Speed == 1.5 && p.PreferredQuality == -1, "independent playback options persist");
        Navigate(PageId.Later);
        AssertQA(cards?.VerticalCacheLength == 0, "economy does not prefetch outside the view");
        Navigate(PageId.Settings);
        await Task.Delay(230);
        await Choose("流畅");
        AssertQA(refreshTimer?.IsEnabled == true && !MayRefreshFeed, "smooth enables a guarded timer and skips settings");
        Navigate(PageId.History);
        AssertQA(!MayRefreshFeed, "automatic refresh never opens the library");
        const string url = "https://i0.hdslb.com/bfs/archive/0123456789012345678901234567890123456789.jpg";
        var stalled = FixtureVideo with { Id = "BV0000000000", Cover = url };
        var mock = pages[PageId.Home];
        mock.Items = [stalled];
        mock.Loaded = true;
        mock.Stale = false;
        mock.Notice = mock.Query = "";
        mock.Page = 1;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "Morning.jpg"), covers.CachePath(url), true);
        Navigate(PageId.Home);
        await Until(() => GetThumbnail(url) != null);
        foreground = true;
        AssertQA(cards?.VerticalCacheLength > 2 && MayRefreshFeed, "smooth can update a visible public first page");
        mock.Query = "sample";
        AssertQA(!MayRefreshFeed, "no periodic queries");
        mock.Query = "";
        mock.Stale = true;
        AssertQA(!MayRefreshFeed, "no retry of a blocked public feed");
        mock.Stale = false;
        foreground = false;
        AssertQA(!MayRefreshFeed, "background window does not refresh");
        foreground = true;
        var bitmap = GetThumbnail(url);
        var timer = Stopwatch.StartNew();
        OpenItem(stalled);
        AssertQA(poster != null && ReferenceEquals(bitmap, poster) && PosterVisible(), "reuses decoded artwork on the click without awaiting a request");
        LogTest($"Cover assigned in {timer.ElapsedMilliseconds} ms");
        AssertQA(!MayRefreshFeed, "playback suppresses updates");
        await Until(() => web?.View != null);
        await Capture("poster");
        AssertQA(PosterVisible() && web is { InsidePlayerWindow: false }, "poster stays visible while web content is not fitted");
        string url2 = url.Replace("0123", "7654", StringComparison.Ordinal);
        File.Copy(covers.CachePath(url), covers.CachePath(url2), true);
        OpenItem(stalled with { Cover = url2 });
        await Until(() => poster != null && !ReferenceEquals(poster, bitmap));
        AssertQA(PosterVisible(), "uses disk artwork when no thumbnail is displayed");
        OpenItem(FixtureVideo with { Cover = url });
        await Until(() => shownStream && web?.Visible == true && poster == null && posterPopup == null, 12000);
        AssertQA(FadeDuration == 0 || posterTransitions == 1, "transition finishes once and releases the image");
        AssertQA(await FixtureRead(web!, "playbackRate") == 1.5, "remembered rate applies on open");
        EndPlayback();
        Navigate(PageId.Settings);
        await Task.Delay(250);
        await Choose("均衡");
        AssertQA(refreshTimer?.IsEnabled != true && prefs.Speed == 1.5, "switching back stops the timer and preserves explicit settings");
        Navigate(PageId.Home);
        await Until(() => cards?.TryGetElement(0) != null);
        var playing = await FixtureStart();
        await Until(() => cards!.ItemsSource == null, 4000);
        AssertQA(cards!.ItemsSource == null, "balanced releases public cards while watching");
        await playing.PlayPauseAsync();
        await Until(() => playing.Paused);
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.Minimize();
        await Until(() => playing.View!.MemoryUsageTargetLevel.ToString() == "Low", 3800);
        AssertQA(playing.Paused && playing == web, "paused minimized browser enters low memory priority");
        presenter.Restore();
        await Until(() => playing.View!.MemoryUsageTargetLevel.ToString() == "Normal", 3800);
        AssertQA(playing.Paused, "restoring normal memory priority does not unpause");
        ToggleMini();
        await Until(() => cards?.TryGetElement(0) != null);
        AssertQA(miniMode && cards.ItemsSource != null && !MayRefreshFeed, "floating playback restores browsing without periodic refresh");
        var kept = cards.ItemsSource;
        RestoreMain();
        AssertQA(kept != null && cards.ItemsSource == kept, "rapid changes of window preserve cards for a short interval");
        await Task.Delay(180);
        ToggleMini();
        await Task.Delay(1650);
        AssertQA(miniMode && cards.ItemsSource == kept && cards.TryGetElement(0) != null, "a delayed release cannot clear a visible feed");
        RestoreMain();
        await Until(() => cards.ItemsSource == null, 4000);
        EndPlayback();
        await Until(() => cards.TryGetElement(0) != null);
        AssertQA(cards.ItemsSource != null && List.Items.Count == 1, "return restores the same cards without a new feed request");
    }

    bool PosterVisible() => screen?.Children.OfType<Image>().Any(i => poster != null && i.Source == poster) == true;
}
#endif
