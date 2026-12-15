#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task SpeedChecks(string scenario)
    {
        mutedForCheck = true;
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        if (scenario == "fastfeed")
        {
            db.SaveBrowse("home-1", [FixtureVideo]);
            ChooseTopic(1, false);
            AssertQA(fetching && List.Stale && List.Items.SingleOrDefault()?.Id == FixtureVideo.Id, "category snapshot visible before the request");
            AssertQA(warningBox!.Visibility == Visibility.Visible && warning!.Text.Contains("刷新"), "old data is labelled");
            CancelBrowse();
            db.SaveBrowse("live", [new Item { Kind = MediaKind.Live, Title = "旧的直播", Id = "123" }]);
            Navigate(PageId.Live);
            AssertQA(List.Items.Count == 1 && List.Stale && warning!.Text.Contains("待核实"), "live snapshots identify unverified status");
            CancelBrowse();
            Navigate(PageId.Later);
            AssertQA(!List.Items.Any(i => i.Id == "123" || i.Id == FixtureVideo.Id), "personal list cannot inherit a public snapshot");
            return;
        }
        if (scenario == "append")
        {
            List.Items = [FixtureVideo];
            ApplyFeed(false);
            await Until(() => cards?.TryGetElement(0) != null);
            var source = cards!.ItemsSource;
            var first = ((Grid)cards.TryGetElement(0)).Children[0];
            List.Items.Add(FixtureVideo with { Id = "BV0000000123" });
            ApplyFeed(true);
            await Task.Delay(250);
            AssertQA(cards.ItemsSource == source && cards.TryGetElement(1) != null &&
                ((Grid)cards.TryGetElement(0)).Children[0] == first, "append preserves live first tile and source");
            List.Items[1] = List.Items[1] with { Title = "增量更新" };
            ApplyFeed(true);
            await Task.Delay(250);
            AssertQA(Descendant<TextBlock>(cards.TryGetElement(1), t => t.Text == "增量更新") != null &&
                ((Grid)cards.TryGetElement(0)).Children[0] == first, "only changed tile is redrawn");
            List.Items.RemoveAt(0);
            ApplyFeed(true);
            await Task.Delay(250);
            AssertQA(Descendant<TextBlock>(cards.TryGetElement(0), t => t.Text == "增量更新") != null &&
                cards.TryGetElement(1) == null, "removal shifts next tile into place");
            return;
        }
        if (scenario == "budget")
        {
            foreground = true;
            var info = new MemoryInfo { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryInfo>() };
            if (GlobalMemoryStatusEx(ref info))
                LogTest($"Physical load={info.Load}% available={info.Available / 1048576UL} MiB");
            CheckBudget(null, EventArgs.Empty);
            bool pressure = memoryTight;
            ConsiderPlayer(pageHost, FixtureVideo);
            if (pressure)
            {
                await Task.Delay(800);
                AssertQA(memoryTight && !standby.Occupied && cards!.VerticalCacheLength == 0, "real pressure suppresses preheat");
            }
            else
            {
                await Until(() => standby.PreparedView != null, 7000);
                AssertQA(standby.PreparedView!.IsMuted, "normal budget permits blank preheat");
            }
            var active = await FixtureStart();
            await CheckMotion("after budget decision");
            AssertQA(web == active, "normal click still starts in current budget");
            EndPlayback();
            return;
        }
        if (scenario == "adaptive")
        {
            presenter.Minimize();
            await Task.Delay(600);
            AssertQA(cards!.ItemsSource == null && cards.VerticalCacheLength == 0, "minimize drops hidden public tiles");
            presenter.Restore();
            await Until(() => cards.ItemsSource != null);
            AssertQA(cards.VerticalCacheLength > 0, "restore resets cache budget");
            ApplyBudget(true);
            AssertQA(!CanReservePlayer && cards.VerticalCacheLength == 0, "memory pressure disables preheating and overscan");
            ApplyBudget(false);
            AssertQA(cards.VerticalCacheLength > 0, "cover budget recovers");
            return;
        }
        if (scenario == "precheck")
        {
            cache.Add(FixtureVideo, SamplePath, true);
            await Until(() => cache.Find(FixtureVideo) != null);
            var file = cache.PathOf(cache.Find(FixtureVideo)!);
            foreground = true;
            ConsiderPlayer(pageHost, FixtureVideo);
            await Task.Delay(1100);
            bool locked = false;
            try { using var writer = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
            catch (IOException) { locked = true; }
            AssertQA(locked && !standby.Occupied, "offline preparation holds read-only file instead of a browser");
            OpenItem(FixtureVideo);
            await Until(() => shownStream);
            AssertQA(playingFromCache && media != null, "prepared copy starts in native player");
            AssertQA(cache.VerificationPasses == 1 && cache.VerificationJoins == 1 && verifiedFile?.Path == file, "precheck and native player share the verified file");
            bool readOnly = false;
            try { using var writer = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
            catch (IOException) { readOnly = true; }
            AssertQA(readOnly, "cache stays read-only for entire playback");
            EndPlayback();
            AssertQA(verifiedFile == null && cache.TransferLimitMiBs == prefs.LimitMiBs, "closing a cached video releases the file and throttle");
            return;
        }
        if (scenario == "smart")
        {
            var h = await FixtureStart();
            await CheckMotion("before minimize");
            presenter.Minimize();
            await Task.Delay(850);
            AssertQA(miniMode && mini!.IsTopmost && web == h, "minimize pins same running player");
            AssertQA(cards?.ItemsSource == null, "automatic mini does not decode hidden grid");
            presenter.Restore();
            await Until(() => !miniMode);
            AssertQA(web == h && shownStream, "restoring returns same player");
            ToggleMini();
            presenter.Minimize();
            await Task.Delay(450);
            presenter.Restore();
            await Task.Delay(450);
            AssertQA(miniMode, "manual mini is independent");
            RestoreMain();
            await Task.Delay(380);
            SetPreference(prefs with { SmartMini = false });
            presenter.Minimize();
            await Task.Delay(500);
            AssertQA(!miniMode && web == h, "disabled smart mini leaves playback in main window");
            presenter.Restore();
            EndPlayback();
            return;
        }
        if (scenario == "shot")
            OpenItem(new Item { Kind = MediaKind.Video, Id = FixtureVideo.Id, Title = "进度预览" });
        else
            OpenLocal(SamplePath);
        await Until(() => shownStream && (media?.PlaybackSession.Position.TotalSeconds > .1 || web?.Duration > 5), 25000);
        await RevealChecks();
        deck!.KeepOpen = true;
        bool HasImage() => VisualTreeHelper.GetOpenPopupsForXamlRoot(deck!.Root.XamlRoot)
            .Any(p => p.Child is FrameworkElement child && Descendant<Image>(child, i =>
                AutomationProperties.GetName(i) == "进度预览" && i.Source != null) != null);
        if (scenario == "thumb-budget")
        {
            // Exercise both policies explicitly on a single silent local clip.
            // Never change the machine's memory settings or the other scenarios.
            LogTest("Budget at start: pressure=" + memoryTight);
            memorySample.Stop();
            ApplyBudget(true);
            timeline!.PreviewAt(.67);
            await Task.Delay(480);
            AssertQA(!HasImage() && timeline.PreviewText == "00:13" && composition == null,
                "pressure keeps timestamp and skips decoder");
            timeline.ClearPreview();
            ApplyBudget(false);
        }
        timeline!.PreviewAt(.67);
        await Until(HasImage, 11000);
        AssertQA(HasImage() && (media?.PlaybackSession.Position.TotalSeconds ?? web!.Position) < 12, "timeline shows frame without seeking");
        await Capture("preview", VisualTreeHelper.GetOpenPopupsForXamlRoot(deck!.Root.XamlRoot).Select(p => p.Child)
            .OfType<FrameworkElement>().First(child => Descendant<Image>(child, i => AutomationProperties.GetName(i) == "进度预览") != null));
        timeline.PreviewAt(.2);
        await Task.Delay(420);
        AssertQA(HasImage() && !shotsUnavailable, "hover moves the open preview");
        timeline.PreviewAt(.75);
        timeline.ClearPreview();
        await Task.Delay(400);
        AssertQA(!HasImage(), "leaving timeline dismisses thumbnail");
        await Task.Delay(3700);
        AssertQA(sheet == null && composition == null, "preview releases decoder and sheet on idle");
        EndPlayback();
    }
}
#endif
