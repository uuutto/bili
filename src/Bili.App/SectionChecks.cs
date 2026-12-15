#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    Button FindTab(string name)
    {
        root.UpdateLayout();
        return Descendant<Button>(filterRow!, b => AutomationProperties.GetName(b) == name)
            ?? throw new Exception("Missing tab " + name);
    }

    async Task SectionChecks()
    {
        AssertQA(new[] { PageId.Dynamics, PageId.Popular, PageId.Ranking }.All(id => navButtons.ContainsKey(id)), "dedicated dynamics, popular and ranking navigation");
        InvokeButton(navButtons[PageId.Dynamics]);
        await Until(() => route == PageId.Dynamics && !fetching);
        AssertQA(!HasProfile && List.Items.Count == 0 && Descendant<Button>(noItems!, b => AutomationProperties.GetName(b).Contains("登录")) != null, "guest dynamics clearly offers login");
        await Capture("guest-dynamics");
        InvokeButton(navButtons[PageId.Popular]);
        await Until(() => route == PageId.Popular && !fetching, 29000);
        AssertQA(List.Items.Count > 0 && List.Notice == "" && List.HasMore, "native popular first page");
        int before = List.Items.Count;
        LoadPage(true, false);
        await Until(() => !fetching, 28000);
        AssertQA(List.Items.Count > before && List.Items.Select(i => i.Id).Distinct().Count() == List.Items.Count, "popular appends unique cards");
        InvokeButton(FindTab("入站必刷"));
        await Until(() => !fetching, 28000);
        AssertQA(!List.HasMore && List.Items.Count > 0 && List.Notice == "" && List.TopicIndex == 1, "classics loads a different full list");
        await Capture("popular");
        InvokeButton(navButtons[PageId.Ranking]);
        await Until(() => route == PageId.Ranking && !fetching, 28000);
        LogTest("Rank result " + List.Items.Count + " first=" + List.Items.FirstOrDefault()?.Rank + " more=" + List.HasMore + " notice=" + List.Notice);
        AssertQA(List.Items.Count >= 10 && List.Notice == "" && List.Items[0].Rank == 1 && !List.HasMore, "ranked feed displays real positions");
        var top = List.Items.First();
        var snapshot = db.ReadBrowse("ranking");
        AssertQA(snapshot.Count > 0 && snapshot[0].Rank == 1 && snapshot[0].Id == top.Id, "public chart cache preserves positions");
        sampledProcesses.UnionWith(BrowserContext.RankTestProcesses);
        AssertQA(BrowserContext.RankTestProcesses.Length > 1, "observed the public chart renderer");
        File.WriteAllText(Path.Combine(ResultDir, "samples.csv"), "phase,sample,processes,cpu_pct,private_ws_mib,ws_mib,private_commit_mib\n");
        await Measure("Ranking", 8, true);
        AssertQA(web == null && Snapshot(true).Count == 1, "the ranking page releases its browser processes after reading");
        Navigate(PageId.Home);
        Navigate(PageId.Ranking);
        AssertQA(!fetching && List.Items[0].Id == top.Id, "returning to the loaded chart does not create another browser");
        await Capture("chart");
        AssertQA(Descendant<TextBlock>(cards!, t => t.Text == "1") != null, "rank appears in a rendered card");
        SetPreference(prefs with
        {
            Brightness = Brightness.Dark,
            Palette = Choices[3].Id
        }, true);
        Navigate(PageId.Ranking);
        await Capture("chart-dark");
        AssertQA(List.Items.First().Id == top.Id && List.Items.First().Rank == 1, "ranking survives a palette change");
        mutedForCheck = true;
        var topCard = Descendant<Button>(cards!, b => AutomationProperties.GetName(b).StartsWith("播放 第 1 名 "));
        AssertQA(topCard != null, "ranked card is accessible by its position");
        InvokeButton(topCard!);
        await Until(() => OnWatch && now?.Id == top.Id && web?.SoundReady == true, 28000);
        await CheckMotion("from ranking");
        Back();
        await Until(() => !OnWatch);
        AssertQA(route == PageId.Ranking && List.Items.First().Id == top.Id, "returning from playback keeps the chart");
        InvokeButton(FindTab("分区榜"));
        await Until(() => libraryWindow?.Content is Grid block && Descendant<TextBlock>(block, t => t.Text == "www.bilibili.com") != null, 26000);
        AssertQA(libraryWindow?.Page == PageId.Ranking, "official chart directory opens inside client");
        libraryWindow!.Close();
        await Until(() => libraryWindow == null);
        Navigate(PageId.Popular);
        AssertQA(List.TopicIndex == 1 && List.Items[0].Rank == 0, "popular and ranking preserve independent state");
        InvokeButton(FindTab("每周必看"));
        await Until(() => libraryWindow?.Content is Grid weekly && Descendant<TextBlock>(weekly, t => t.Text == "www.bilibili.com") != null, 26000);
        AssertQA(libraryWindow?.Page == PageId.Popular, "official weekly selection opens inside client");
        libraryWindow!.Close();
        await Until(() => libraryWindow == null);
        Navigate(PageId.Home);
        AssertQA(List.Query == "" && List.Items.Count > 0 && List.Items.All(i => i.Rank == 0), "discovery remains independent");
    }

    async Task SocialChecks()
    {
        var local = new Item { Id = "2468", Title = "本机关注", Kind = MediaKind.Live };
        db.Add(PageId.Live, local);
        var profile = account!.Begin();
        var user = new Viewer(314159, "测试用户", "");
        account.Commit(profile, new AccountStatus(LoginState.Verified, user));
        AcceptViewer(user);
        const string feed = """
        {"code":0,"data":{"has_more":true,"offset":"555555","items":[
          {"id_str":"71","type":"DYNAMIC_TYPE_AV","modules":{"module_author":{"name":"测试 UP 主","pub_ts":1780188030},"module_dynamic":{"major":{"archive":{"bvid":"BV11pCEzHEA2","title":"投稿视频","duration_text":"03:06"}}}}},
          {"id_str":"72","type":"DYNAMIC_TYPE_WORD","modules":{"module_author":{"name":"摄影笔记"},"module_dynamic":{"desc":{"text":"早上去山里拍照，雾散了以后，山谷里是出乎意料的蓝。"}}}}]}}
        """;
        const string rooms = """
        {"code":0,"data":{"totalPage":2,"list":[{"uid":314,"roomid":1001,"title":"第一间","uname":"正在播","live_status":1},{"uid":315,"roomid":1002,"title":"第二间","uname":"待开播","live_status":0}]}}
        """;
        BrowserContext.LibraryFixture = url => url.Contains("/xfetter/") ?
            """{"code":0,"data":{"rooms":[{"room_id":1001,"uid":314,"title":"第一间","uname":"正在播"}]}}""" :
            url.Contains("/user/following") ? url.Contains("page=2&") ?
            """{"code":0,"data":{"totalPage":2,"list":[{"uid":316,"roomid":1003,"title":"另一间","live_status":0}]}}""" : rooms :
            url.Contains("offset=555555") ? """{"code":0,"data":{"has_more":false,"items":[{"id_str":"75","modules":{"module_dynamic":{"desc":{"text":"下一页"}}}}]}}""" : feed;
        AssertQA(navButtons.ContainsKey(PageId.Dynamics), "account dynamics is reachable");
        Navigate(PageId.Dynamics);
        await Until(() => !fetching, 25000);
        AssertQA(AccountMode && List.Items.Count == 2 && List.Items.Last().Kind == MediaKind.Post && List.HasMore, "timeline loads video and text using selected profile");
        await Capture("account-dynamics");
        var firstRows = cards!.ItemsSource;
        AssertQA(CanReuseLibrary(List), "current account list can be revisited immediately");
        List.FreshUntil = 0;
        AssertQA(!CanReuseLibrary(List), "expired account data triggers refresh");
        var primary = List.Items[0];
        AssertQA(Actions(primary).Items.OfType<MenuFlyoutItem>().Any(i => i.Text.Contains("原动态") || i.Text.Contains("查看完整动态")), "original post remains accessible from video card");
        LoadPage(true, false);
        await Until(() => !fetching, 24000);
        AssertQA(ReferenceEquals(cards!.ItemsSource, firstRows), "account append preserves original cards and source");
        AssertQA(List.Items.Count == 3 && List.Items.Last().Title == "下一页" && !List.HasMore, "timeline pagination");
        InvokeButton(FindTab("视频"));
        await Until(() => !fetching, 24000);
        AssertQA(List.Items.Single().Kind == MediaKind.Video, "video feed excludes text");
        Navigate(PageId.Live);
        InvokeButton(FindTab("我的关注"));
        await Until(() => !fetching, 24000);
        LogTest("live: " + List.Items.Count + " " + List.Notice);
        AssertQA(AccountMode && List.Items.Count == 2 && List.HasMore && List.Items.All(i => i.Id != local.Id), "signed live follows show no unrelated local items");
        await Capture("account-follows");
        AssertQA(Descendant<TextBlock>(cards!, t => t.Text == "直播中") != null && Descendant<TextBlock>(cards!, t => t.Text == "未开播") != null, "honest live and offline status badges");
        LoadPage(true, false);
        await Until(() => !fetching, 24000);
        AssertQA(List.Items.Count == 3 && !List.HasMore, "live follow paging");
        InvokeButton(FindTab("只看开播"));
        await Until(() => !fetching, 24000);
        AssertQA(List.Items.Single() is { OnAir: true, Id: "1001" }, "only live accounts");
        search.Text = "正在播";
        RunSearch();
        AssertQA(AccountMode && List.Items.Single().Id == "1001", "search remains in cloud follow list");
        search.Text = "";
        RunSearch();
        InvokeButton(FindTab("本机关注"));
        await Until(() => !fetching);
        AssertQA(!AccountMode && List.Items.Single().Id == local.Id, "old follows remain in a separate local tab");
        InvokeButton(FindTab("我的关注"));
        await Until(() => !fetching, 24000);
        AssertQA(List.Items.Count == 2 && List.Items.First().Id == "1001", "returning to account fetches the current first page");
        AssertQA(Actions(List.Items[0]).Items.OfType<MenuFlyoutItem>().Any(i => i.Text.Contains("账号关注")), "explicit action to manage account follows");
        var previousRoom = List.Items[0];
        InvokeButton(FindTab("全部"));
        await Until(() => !fetching, 26000);
        AssertQA(!AccountMode && AutomationProperties.GetName(FollowButton(previousRoom)).StartsWith("账号已关注"), "verified follow status is retained outside the account tab");
        InvokeButton(FindTab("我的关注"));
        await Until(() => !fetching, 24000);
        root.UpdateLayout();
        for (int i = 1; i >= 0; i--)
        {
            await Until(() => cards?.TryGetElement(i) != null);
            var tile = cards!.TryGetElement(i)!;
            var heart = Descendant<Button>(tile, b => AutomationProperties.GetName(b) == "账号已关注 · 管理关注");
            var uid = 314 + i;
            AssertQA(heart != null && List.Items[i].AuthorId == uid, $"account follow card {i} is bound to {uid}");
            LogTest($"Visual first is card {i} = {ReferenceEquals(heart, Descendant<Button>(cards, b => AutomationProperties.GetName(b) == "账号已关注 · 管理关注"))}");
            InvokeButton(heart!);
            await Until(() => libraryWindow?.Content is Grid profileGrid && Descendant<TextBlock>(profileGrid, t => t.Text == "space.bilibili.com") != null, 26000);
            LogTest($"Card {i} opened {libraryWindow!.AddressUrl}");
            AssertQA(libraryWindow.AddressUrl == $"https://space.bilibili.com/{uid}", "heart opens the correct creator in the signed profile");
            if (i != 0)
            {
                libraryWindow.Close();
                await Until(() => libraryWindow == null && !fetching && List.Items.Count == 2, 22000);
                root.UpdateLayout();
            }
        }
        BrowserContext.LibraryFixture = _ => """{"code":0,"data":{"totalPage":1,"list":[{"uid":315,"roomid":1002,"title":"第二间","uname":"待开播","live_status":0}]}}""";
        libraryWindow!.Close();
        await Until(() => libraryWindow == null && !fetching && List.Items.Count == 1, 22000);
        AssertQA(List.Items.Single().Id == "1002" && db.Contains(PageId.Live, local), "closing the profile refreshes follows without changing local data");
        AssertQA(!confirmedRooms.Contains(previousRoom.Id) && confirmedRooms.Contains("1002"), "refreshed membership drops removed rooms");
        BrowserContext.LibraryFixture = _ => """{"code":-352}""";
        RefreshPage();
        await Until(() => !fetching, 24000);
        AssertQA(AccountMode && List.Stale && List.Items.All(i => i.Id != local.Id), "throttled follows never become local rows");
        BrowserContext.LibraryFixture = _ => """{"code":-101}""";
        RefreshPage();
        await Until(() => !fetching, 24000);
        AssertQA(viewer == null && List.Items.Count == 0 && pages[PageId.Dynamics].Items.Count == 0 && confirmedRooms.Count == 0, "session expiration clears both social pages");
        BrowserContext.LibraryFixture = null;
        // The test profile has never signed into the service. Confirm that
        // each real endpoint sees a guest and rejects personal data access.
        foreach (var (page, filtered) in new[] { (PageId.Dynamics, false), (PageId.Live, false), (PageId.Live, true) })
        {
            bool rejected = false;
            try
            {
                await SignedContext(profile).LibraryAsync(Handle, page, AccountLibrary.Start(page, filtered), lifetime.Token);
            }
            catch (CatalogError error) when (error.SessionExpired)
            {
                rejected = true;
            }
            AssertQA(rejected, $"real {(filtered ? "on-air" : page.ToString())} endpoint rejects the isolated guest");
        }
        await ClearProfileAsync();
        AssertQA(!HasProfile && db.Contains(PageId.Live, local) && List.Items.Single().Id == local.Id, "logout restores local follows without account data");
        Navigate(PageId.Dynamics);
        AssertQA(!fetching && List.Items.Count == 0, "logged out timeline stays private");
    }
}
#endif
