#if BILI_QA
using System.Runtime.InteropServices;
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task MaintenanceChecks()
    {
        var sample = Item.Local(SamplePath) with { Duration = 25 };
        db.Add(PageId.History, sample);
        db.SavePosition(sample, 8);
        db.SetRecovery(sample);
        var recovery = RecoverPlayback();
        await Until(() => currentDialog?.IsLoaded == true);
        AssertQA(now == null, "recovery waits for explicit consent");
        currentDialog!.Hide();
        await recovery;
        AssertQA(db.TakeRecovery() == null && now == null, "cancel consumes recovery once");
        Navigate(PageId.Settings);
        var clean = CleanCaches();
        await Until(() => currentDialog?.IsLoaded == true);
        AssertQA(Descendant<CheckBox>(currentDialog!, _ => true)!.IsChecked == false, "cleanup starts with no selection");
        await Capture("cleanup", currentDialog);
        currentDialog!.Hide();
        await clean;
        var update = CheckUpdate();
        await Until(() => currentDialog?.IsLoaded == true);
        AssertQA(Descendant<TextBox>(currentDialog!, _ => true)!.Text.Length == 0, "no preconfigured publisher");
        currentDialog!.Hide();
        await update;
        AssertQA(!installing && db.Position(sample) == 8, "cancel preserves data");
        db.SetRecovery(sample);
        var resume = RecoverPlayback();
        await Until(() => currentDialog?.IsLoaded == true);
        InvokeButton(Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton")!);
        await resume;
        await Until(() => watching && media?.PlaybackSession.Position.TotalSeconds >= 7);
        AssertQA(now?.PartKey == sample.PartKey && media!.PlaybackSession.Position.TotalSeconds < 13, "consent resumes at saved offset");
        EndPlayback();
        AssertQA(db.TakeRecovery() == null, "normal playback close clears recovery");
        var diagnostic = Diagnose();
        await Until(() => currentDialog?.IsLoaded == true);
        await Capture("network", currentDialog);
        currentDialog!.Hide();
        await diagnostic;
        AssertQA(!modal && !closing, "diagnostic closes normally");
    }

    async Task CacheLibraryChecks()
    {
        SetPreference(prefs with { LimitMiBs = 1, Brightness = Brightness.Dark }, true);
        Navigate(PageId.Cache);
        var targets = new[] { "晨湖 01 · 薄雾", "晨湖 02 · 日出", "风景 · 远山" }.Select(n => Path.Combine(ResultDir, n + ".mp4")).ToArray();
        foreach (var path in targets) File.Copy(SamplePath, path);
        var preview = ConfirmImports([.. targets, targets[1]]);
        await Until(() => currentDialog?.IsLoaded == true);
        AssertQA(!currentDialog!.IsPrimaryButtonEnabled && cache.Snapshot.Count == 0, "preview is read-only and confirmation requires authorization");
        currentDialog.Hide();
        await preview;
        AssertQA(cache.Snapshot.Count == 0, "cancel creates no tasks");
        var apply = ConfirmImports([.. targets, targets[1]]);
        await Until(() => currentDialog?.IsLoaded == true);
        Descendant<CheckBox>(currentDialog!, _ => true)!.IsChecked = true;
        await Until(() => currentDialog!.IsPrimaryButtonEnabled);
        InvokeButton(Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton")!);
        await apply;
        await Until(() => cachePanel?.Rows.Count == 3);
        var panel = cachePanel!;
        InvokeButton(panel.Pause);
        await Until(() => cache.Snapshot.Count(j => j.State == JobState.Paused) >= 2 && panel.Resume.IsEnabled);
        AssertQA(cache.Snapshot.Count == 3, "batch deduplicates and pauses");
        panel.Search.Text = "远山";
        await Until(() => panel.Matches.Count == 1);
        InvokeButton(panel.Resume);
        await Until(() => panel.Matches.SingleOrDefault()?.Complete == true);
        AssertQA(cache.Snapshot.Any(j => j.State == JobState.Paused) && cachePanel == panel && panel.Search.Text == "远山", "filtered resume spares unrelated rows and preserves search");
        panel.Search.Text = "";
        panel.Order.SelectedIndex = 2;
        await Until(() => panel.Matches.Count == 3);
        await Capture("library");
        panel.Status.SelectedIndex = 3;
        await Until(() => panel.Matches.All(j => j.State == JobState.Paused));
        InvokeButton(panel.Resume);
        await Until(() => cache.Snapshot.All(j => j.Complete) && panel.Matches.Count == 0);
        AssertQA(panel.Rows.Count == 0 && panel.Empty.IsLoaded, "state filter removes finished rows");
        panel.Status.SelectedIndex = 1;
        AppWindow.Resize(new SizeInt32((int)(600 * Scale), (int)(620 * Scale)));
        await Task.Delay(400);
        await Capture("compact");
        AssertQA(panel.Rows.Count == 3 && panel.Search.ActualWidth > 120, "compact layout keeps search usable");
        Navigate(PageId.Settings);
        AssertQA(cachePanel == null, "leaving releases cached controls");
    }
    async Task CustomLayoutChecks()
    {
        var original = List.Items;
        SetPreference(prefs with { AccentHex = "B79AFF", NavOrder = [PageId.Live, PageId.Home], HiddenLinks = [PageId.Popular],
            CardSpace = 0, CardColumns = 4, KeepSearch = true, Brightness = Brightness.Dark, BlackPaper = true }, true);
        RenderNav();
        ResizeFeed();
        AssertQA(navButtons.Keys.First() == PageId.Live && !navButtons.ContainsKey(PageId.Popular) && navButtons.ContainsKey(PageId.Settings), "navigation order and hidden entry");
        AssertQA(Paper.Color == Rgb("000000") && Accent.Color == Rgb("B79AFF"), "OLED background and custom accent");
        AssertQA(columns == 4 && layout!.MinColumnSpacing == 10 && List.Items == original, "compact layout preserves feed");
        RememberTerm("风光");
        RememberTerm("音乐");
        RememberTerm("风光");
        AssertQA(db.LoadPreferences().RecentTerms.SequenceEqual(new[] { "风光", "音乐" }), "search history is unique and recent first");
        await Capture("layout");
        search.Focus(FocusState.Keyboard);
        foreground = true;
        Suggest();
        await Until(() => suggestions?.Child is FrameworkElement { IsLoaded: true });
        AssertQA(suggestions!.IsOpen, "recent search suggestions open on focus");
        var clearSearch = Descendant<Button>(suggestions.Child, b => AutomationProperties.GetName(b) == "清除搜索记录");
        AssertQA(clearSearch != null, "clear search accessible");
        InvokeButton(clearSearch!);
        await Until(() => suggestions == null);
        AssertQA(db.LoadPreferences().RecentTerms.Length == 0, "clear search persists and dismisses suggestions");
        Navigate(PageId.Settings);
        var nav = EditNav();
        await Until(() => currentDialog?.IsLoaded == true);
        currentDialog!.Hide();
        await nav;
        AssertQA(prefs.HiddenLinks.Contains(PageId.Popular), "cancel preserves sidebar");
        var color = ChooseAccent();
        await Until(() => currentDialog?.IsLoaded == true);
        currentDialog!.Hide();
        await color;
        AssertQA(prefs.AccentHex == "B79AFF", "cancel preserves color");
        SetPreference(prefs with { Glass = true }, true);
        AssertQA(side.Background is AcrylicBrush, "optional acrylic");
        SetPreference(prefs with { Performance = PerformanceMode.Economy });
        AssertQA(side.Background is SolidColorBrush, "economy disables acrylic");
    }

    async Task FavoritesChecks()
    {
        mutedForCheck = true;
        var name = account!.Begin();
        var test = new Viewer(12345, "本机测试", "");
        account.Commit(name, new AccountStatus(LoginState.Verified, test));
        AcceptViewer(test);
        BrowserContext.LibraryFixture = url =>
            url == AccountLibrary.FolderUrl(test.Id) ? """{"code":0,"data":{"list":[{"id":21,"title":"音乐现场"}]}}""" :
            url == AccountLibrary.FavoriteUrl(21, 1) ? """{"code":0,"data":{"medias":[{"type":2,"bvid":"BV11pCEzHEA2","title":"音乐 第一集","upper":{"name":"演示"}},{"type":2,"bvid":"BV11pCEzHEB2","title":"音乐 第二集","upper":{"name":"演示"}}],"has_more":false}}""" : null;
        var task = BrowseFavorites();
        await Until(() => currentDialog?.IsLoaded == true);
        var list = Descendant<ListView>(currentDialog!, _ => true)!;
        await Until(() => list.Items.Count == 2);
        var box = Descendant<TextBox>(currentDialog!, b => b.PlaceholderText.StartsWith("搜索"))!;
        box.Text = "第二集";
        await Until(() => list.Items.Count == 1);
        AssertQA(!currentDialog!.IsPrimaryButtonEnabled, "filter clears selection");
        box.Text = "";
        await Until(() => list.Items.Count == 2);
        list.SelectedIndex = 0;
        await Capture("favorites", currentDialog);
        InvokeButton(Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton")!);
        await task;
        await Until(() => shownStream);
        AssertQA(laterSource?.Profile == name && laterSource.Group == "音乐现场" && Upcoming()?.Id == "BV11pCEzHEB2", "favorite rail and next keep profile");
        Later(FixtureVideo);
        AssertQA(laterSource!.Items.Length == 2 && !db.Contains(PageId.Later, laterSource.Items[1]), "local change never replaces favorites");
        BrowserContext.LibraryFixture = null;
        EndPlayback(false);
        await ClearProfileAsync();
        var first = FixtureVideo.AtPage(2);
        var second = first with { Id = "BV11pCEzHEB2", Title = "第二集" };
        OpenItem(first with { Collection = new Series("合集", [first, second]) });
        await Until(() => shownStream);
        AssertQA(Upcoming()?.Key == second.Key && laterSource?.Group == "合集", "season feeds next");
        SetPreference(prefs with { AutoCollections = false });
        AssertQA(Upcoming() == null && Upcoming(true)?.Key == second.Key, "season can be manual");
        EndPlayback();
    }

    async Task ChapterChecks()
    {
        mutedForCheck = true;
        SetPreference(prefs with { HoldRate = 2.5 });
        OpenItem(FixtureVideo with { Description = "00:00 湖畔\n00:09 晨光" });
        await Until(() => shownStream && watching && timeline?.Chapters.Length == 2);
        ShowScreenControls();
        await Until(() => web!.Duration > 15);
        timeline!.PreviewAt(.62);
        AssertQA(timeline.Current.Text.Contains("晨光"), "timeline finds current chapter");
        timeline.ClearPreview();
        StartMouseHold();
        await Task.Delay(380);
        AssertQA(holdActive && await FixtureRead(web!, "playbackRate") == 2.5 && prefs.Speed == 1, "custom hold temporarily accelerates");
        StopMouseHold();
        await Task.Delay(380);
        AssertQA(!holdActive && await FixtureRead(web!, "playbackRate") == 1 && !PlaybackPaused, "release restores playback without pause");
        SeekVideo(9);
        await Until(() => web!.Position >= 9);
        AssertQA(deck!.HasMessage, "chapter jump reports position");
        await Capture("chapter", CurrentControls);
        ToggleMini();
        await Task.Delay(360);
        AssertQA(timeline!.Chapters.Length == 2, "mini retains chapters");
        EndPlayback();
        OpenItem(Item.Local(SamplePath));
        await Until(() => watching);
        StartMouseHold();
        await Task.Delay(350);
        AssertQA(media!.PlaybackSession.PlaybackRate == 2.5, "local hold accelerates");
        CancelSpace();
        AssertQA(media.PlaybackSession.PlaybackRate == 1, "cancel restores native rate");
        EndPlayback();
        var local = Item.Local(SamplePath);
        db.SavePosition(local, 8);
        OpenItem(local);
        await Until(() => watching && media!.PlaybackSession.Position.TotalSeconds >= 8);
        var restart = Descendant<Button>(CurrentControls, b => AutomationProperties.GetName(b) == "从头播放");
        AssertQA(restart?.Visibility == Visibility.Visible, "resume offers restart");
        InvokeButton(restart!);
        await Until(() => media!.PlaybackSession.Position.TotalSeconds < 3);
        AssertQA(restart!.Visibility == Visibility.Collapsed, "restart seeks and dismisses button");
        EndPlayback();
    }

    async Task LaterAutoChecks()
    {
        mutedForCheck = true;
        memorySample.Stop();
        ApplyBudget(false);
        var one = FixtureVideo.AtPage(2);
        var two = one with { Id = "BV11pCEzHEB2", Title = "第二集" };
        var three = one with { Id = "BV11pCEzHEC2", Title = "最后一集" };
        db.Add(PageId.Later, three);
        db.Add(PageId.Later, two);
        db.Add(PageId.Later, one);
        Navigate(PageId.Later);
        PlayFromList(one);
        await Until(() => shownStream && watching);
        AssertQA(Upcoming()?.Key == two.Key, "later starts at current row");
        lowHeadroom = false;
        AssertQA(ShouldPrepareNext(one, 85, 100) && !ShouldPrepareNext(one, 70, 100), "ordered next gets a bounded head start");
        lowHeadroom = true;
        AssertQA(!ShouldPrepareNext(one, 85, 100), "low memory headroom keeps original lead");
        lowHeadroom = false;
        SetPreference(prefs with { AutoLater = false });
        AssertQA(Upcoming() == null && Upcoming(true)?.Key == two.Key && !db.LoadPreferences().AutoLater, "off preserves manual next");
        SetPreference(prefs with { AutoLater = true });
        QueueVideo(three, true);
        AssertQA(Upcoming()?.Key == three.Key, "explicit queue wins over later");
        playQueue.Clear();
        UpdateQueueEntry();
        await web!.SeekAsync(13);
        await Until(() => nextDetails?.Key == two.Key);
        ToggleMini();
        await web!.SeekAsync(19.5);
        await Until(() => now?.Key == two.Key && watching && shownStream);
        AssertQA(miniMode && preparedHits == 1 && laterSource != null, "automatic handoff in mini retains source and consumes preparation");
        await web!.SeekAsync(13);
        await Until(() => web!.Position > 12);
        CancelNext();
        ConsiderNext();
        AssertQA(nextRead is { IsCompleted: false }, "preparation in flight");
        AdvancePlayback(true);
        await Until(() => shownStream && now?.Key == three.Key);
        AssertQA(preparedHits == 2 && Upcoming() == null && Upcoming(true) == null, "in-flight request joins and list stops at end");
        EndPlayback();
        AssertQA(readyCount == 3 && startupMs > 0 && lastReadyMs > 0, "diagnostic timings recorded once per open");
        AssertQA(samples.Count == 3 && samples.All(x => x.Ready >= 0 && x.Controller >= 0 && x.Navigation >= x.Controller && x.Details >= 0) &&
            samples.First().Motion >= 0 && samples.First().Visible >= 0, "stage metrics recorded separately");
        AssertQA(Distribution([1, 2, -1, 4, 8]).StartsWith("3 / 8 ms"), "median and P95 exclude missing samples");
        Navigate(PageId.Settings);
        var dialog = ShowPerformance();
        await Until(() => currentDialog?.IsLoaded == true);
        await Capture("performance", currentDialog);
        currentDialog!.Hide();
        await dialog;
    }

    async Task LaterRailChecks()
    {
        mutedForCheck = true;
        prefs = prefs with { ResumePlayback = true };
        var first = FixtureVideo;
        var next = FixtureVideo with { Id = "BV11pCEzHEB2", Title = "海岸 · 日出" };
        var last = FixtureVideo with { Id = "BV11pCEzHEC2", Title = "山间 · 风声" };
        db.Add(PageId.Later, last);
        db.Add(PageId.Later, next);
        db.Add(PageId.Later, first);
        Navigate(PageId.Later);
        PlayFromList(first);
        await Until(() => shownStream && web?.Visible == true);
        StackPanel Rail() => (StackPanel)((ScrollViewer)nextBox!.Child).Content;
        Button[] Cards() => Rail().Children.OfType<Button>().Where(b => b.Tag is Item).ToArray();
        AssertQA(laterSource is { Profile: null } && Cards().Select(b => ((Item)b.Tag).Key).SequenceEqual(List.Items.Where(i => i.Key != first.Key).Select(i => i.Key)), "local rail preserves order without current item");
        nextBox!.Background = Paper;
        await Capture("later", nextBox);
        nextBox.Background = null;
        InvokeButton(Cards().Single(b => ((Item)b.Tag).Key == next.Key));
        await Until(() => shownStream && now?.Key == next.Key);
        AssertQA(Cards().Length == 2 && Cards().All(b => ((Item)b.Tag).Key != next.Key), "click keeps later context");
        OpenItem(next.AtPage(2), keepWindow: true);
        await Until(() => shownStream && now?.Page == 2);
        AssertQA(Cards().Length == 2 && Cards().All(b => ((Item)b.Tag).Key != next.Key), "switching parts preserves rail and excludes entire current video");
        ToggleMini();
        await Task.Delay(350);
        ToggleMini();
        AssertQA(Cards().Length == 2, "mini restoration keeps later context");
        Later(last);
        Later(first);
        AssertQA(Cards().Length == 0 && Rail().Children.OfType<TextBlock>().First().Text == "稍后再看", "empty list does not expose unrelated recommendations");
        EndPlayback(false);
        var sample = Item.Local(SamplePath, "晨湖");
        cache.Add(sample, SamplePath, true);
        await Until(() => cache.Find(sample) != null);
        db.Add(PageId.Later, sample);
        for (int i = 0; i < 10; i++)
            db.Add(PageId.Later, first with { Id = $"BV11pCEzHED{i}", Title = $"晨湖 {i}" });
        List.Query = "晨湖";
        LocalPage();
        PlayFromList(sample);
        await Until(() => shownStream && playingFromCache);
        AssertQA(Cards().Length == 8, "offline playback prefers later and creates only eight initial cards");
        InvokeButton(Rail().Children.OfType<Button>().Single(b => b.Tag == null));
        AssertQA(Cards().Length == 10 && Cards().All(b => ((Item)b.Tag).Title.StartsWith("晨湖", StringComparison.Ordinal)), "show more respects search and original scope");
        EndPlayback(false);
        List.Query = "";
        var name = account!.Begin();
        var test = new Viewer(12345, "本机测试", "");
        account.Commit(name, new AccountStatus(LoginState.Verified, test));
        AcceptViewer(test);
        CancelBrowse();
        List.LocalOnly = false;
        List.LibraryProfile = name;
        List.Personal = [new(first, 0, 0), new(last, 6, 0)];
        List.Items = [first, last];
        PlayFromList(first);
        await Until(() => shownStream);
        AssertQA(laterSource?.Profile == name && ((Item)Cards().Single().Tag).Key == last.Key, "account rail isolates personal list");
        InvokeButton(Cards().Single());
        await Until(() => shownStream && now?.Key == last.Key);
        AssertQA(web!.View!.Source.Contains("t=6", StringComparison.Ordinal), "account rail respects progress");
        ResetLibraries("已失效");
        AssertQA(laterSource == null && Rail().Children.OfType<TextBlock>().First().Text == "接着看", "account reset removes personal rail");
        EndPlayback(false);
        await ClearProfileAsync();
        OpenItem(first);
        AssertQA(laterSource == null && Rail().Children.OfType<TextBlock>().First().Text == "接着看", "direct play keeps default rail");
        EndPlayback(false);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint HitTestMini(nint hwnd, uint message, nint wParam, nint lParam);
    async Task MiniSizeChecks()
    {
        prefs = prefs with { Pin = true };
        await FixtureStart();
        ToggleMini();
        await Until(() => mini?.Surface.ActualWidth > 0);
        var m = mini!;
        var w = m.AppWindow;
        var p = w.Position;
        var s = w.Size;
        int Hit(int x, int y) => (int)HitTestMini(m.Hwnd, 0x84, 0, ((p.Y + y) << 16) | ((p.X + x) & 65535));
        var hits = new[] { Hit(1, s.Height/2), Hit(s.Width-2, s.Height/2), Hit(s.Width/2, 1), Hit(s.Width/2, s.Height-2),
            Hit(1,1), Hit(s.Width-2,1), Hit(1,s.Height-2), Hit(s.Width-2,s.Height-2) };
        LogTest("WM_NCHITTEST " + string.Join(",", hits));
        AssertQA(hits.SequenceEqual(new[] {10,11,12,15,13,14,16,17}), "all four edges and corners support native drag");
        var target = new SizeInt32((int)(574 * m.Scale), (int)(266 * m.Scale));
        var area = DisplayArea.GetFromWindowId(w.Id, DisplayAreaFallback.Primary).WorkArea;
        w.MoveAndResize(new RectInt32(area.X + 30, area.Y + 30, target.Width, target.Height));
        await Until(() => Math.Abs(prefs.MiniWidth - 574) < 2 && Math.Abs(prefs.MiniHeight - 266) < 2, 4000);
        AssertQA(m.IsTopmost && web?.Visible == true, "custom size above 528 retains topmost and playback");
        m.SetFullScreen(true);
        await Task.Delay(400);
        m.SetFullScreen(false);
        await Task.Delay(500);
        AssertQA(w.Size == target, "fullscreen exit preserves independent dimensions");
        ToggleMini();
        await Task.Delay(400);
        AssertQA(memoryTight || parkedMini == m && !m.AppWindow.IsVisible, "detached mini hidden and reusable");
        ToggleMini();
        await Task.Delay(600);
        AssertQA(db.LoadPreferences().MiniWidth > 528 && db.LoadPreferences().MiniHeight > 260, "custom dimensions survive preference reload");
        AssertQA(memoryTight || ReferenceEquals(mini, m), "rapid toggle reuses the same window");
        AssertQA(mini!.AppWindow.Size == target && mini.IsTopmost, "reopening restores size and pin");
        AssertQA(mini.MatchAspect(16d / 9) && Math.Abs(mini.AppWindow.Size.Width * .5625 - mini.AppWindow.Size.Height) < 2, "aspect lock matches wide video");
        AssertQA(mini.SetOpacity(70) && mini.OpacityPercent == 70, "opacity applies");
        bool enabled = mini.SetPassThrough(true);
        await Task.Delay(300);
        LogTest($"Enabled={enabled}, passthrough={mini.PassThrough} failure={mini.InputFailure}, popup={screenPopup?.IsOpen}");
        AssertQA(enabled && screenPopup?.IsOpen != true && !mini.CheckingCursor, "click through hides controls and reserves restore key");
        HitTestMini(mini.Hwnd, 0x312, 0x4231, 0);
        await Until(() => !mini.PassThrough);
        AssertQA(mini.CheckingCursor && mini.SetOpacity(100) && mini.MatchAspect(0), "restore hotkey and reset");
        RememberMini();
        AssertQA(db.LoadPreferences().MiniScreens.Any(b => b.Monitor == mini.DisplayName), "per-screen bounds persisted");
        mini.CycleSize();
        AssertQA(Math.Abs(mini.AppWindow.Size.Width * .5625 - mini.AppWindow.Size.Height) < 2, "preset restores aspect ratio");
        RestoreMain();
        ApplyBudget(true);
        AssertQA(parkedMini == null && miniExpiry?.IsEnabled != true, "memory pressure discards hidden window");
        EndPlayback();
    }
}
#endif
