#if BILI_QA
using Microsoft.Web.WebView2.Core;
using System.Text;

namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
    // Exercise the real WebView response and cancellation path with fictional
    // collections, without using a person's account or sending any writes.
    internal static Func<string, string?>? LibraryFixture;
    static void AttachLibraryFixture(CoreWebView2Environment env, WebView view, string url)
    {
        if (LibraryFixture?.Invoke(url) is not string json)
            return;
        view.AddWebResourceRequestedFilter(url, CoreWebView2WebResourceContext.Document);
        view.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri == url && e.Request.Method == "GET")
            {
                var body = new MemoryStream(Encoding.UTF8.GetBytes(json));
                e.Response = env.CreateWebResourceResponse(body.AsRandomAccessStream(), 200, "OK", $"Content-Type: application/json\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\n");
            }
        };
    }
}

internal sealed partial class WebSurface
{
    static Action? SimulatePlayerStall(CoreWebView2Environment env, WebView view, string url)
    {
        var test = Environment.GetEnvironmentVariable("BILI_TEST_CASE");
        if (test is not ("discussion" or "native-fallback" or "opening-sample" or "favorites" or "chapter" or "later-auto" or "watch-list" or "mini-size" or "watch-resume" or "autonext" or "hotkeys" or "actions" or "barlayout" or "warm" or "stall" or "full-sample" or "timeline-sample" or "firstpaint-sample" or "wake-sample" or "state-bridge" or "quality-memory" or "queue" or "continuity" or "bar" or "gestures" or "modes" or "reopen" or "during-dialog" or "focus-loss" or "positions" or "replay" or "guard" or "replace"))
            return null;
        if (!Address.VideoPage(url))
            return null;
        view.AddWebResourceRequestedFilter(url, CoreWebView2WebResourceContext.Document);
        void Respond(WebView sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (e.Request.Uri != url)
                return;
            string html = test != "stall" && !url.Contains("BV0000000000", StringComparison.Ordinal) ? TestPlaybackPage() : "<!doctype html><div id='bilibili-player'><div class='bpx-player-container'><video></video></div></div>";
            var body = new MemoryStream(Encoding.UTF8.GetBytes(html));
            e.Response = env.CreateWebResourceResponse(body.AsRandomAccessStream(), 200, "OK", "Content-Type: text/html");
        }
        view.WebResourceRequested += Respond;
        return () =>
        {
            view.WebResourceRequested -= Respond;
            view.RemoveWebResourceRequestedFilter(url, CoreWebView2WebResourceContext.Document);
        };
    }

    // Self-contained sample for repeatable WebView2 gesture tests, with the
    // supplied silent movie. No external scripts or account state required.
    static string TestPlaybackPage()
    {
        var data = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Morning.mp4")));
        if (Environment.GetEnvironmentVariable("BILI_TEST_CASE") == "firstpaint-sample")
        {
            // A glaring placeholder makes a leaked startup page measurable.
            return $$"""
                <!doctype html><style>body{margin:0;background:white}video{width:100vw;height:100vh;display:block}</style>
                <h1>Startup page</h1>
                <div id="waiting" hidden><div class="bpx-player-container">
                <video autoplay muted playsinline preload="none"></video></div></div>
                <script>setTimeout(()=>{
                  const player=document.querySelector('#waiting');
                  player.hidden=false;
                  player.id='bilibili-player';
                  player.firstElementChild.dataset.screen='web';
                  document.querySelector('h1').remove();
                  const video=player.querySelector('video');
                  video.src='data:video/mp4;base64,{{data}}';
                  video.play();
                },650);</script>
                """;
        }
        return $$"""
            <!doctype html><style>body{margin:0;background:#000}video{width:100vw;height:100vh;display:block}</style>
            <div id="bilibili-player"><div class="bpx-player-container" data-screen="web">
            <video autoplay muted playsinline src="data:video/mp4;base64,{{data}}"></video></div></div>
            <script>
              if ('{{Environment.GetEnvironmentVariable("BILI_TEST_CASE")}}' === 'quality-memory') {
                const root = document.getElementById('bilibili-player');
                const choices = root.appendChild(document.createElement('div'));
                choices.className='bpx-player-ctrl-quality';
                window.changed=[];
                for(const [q,name,badge] of [[0,'自动',''],[16,'360P 流畅',''],[64,'720P 准高清',''],[80,'1080P 高清','登录即享'],[112,'1080P 高码率','大会员']]){
                  const opt=choices.appendChild(document.createElement('button'));
                  opt.className='bpx-player-ctrl-quality-menu-item' + (q===0?' bpx-state-active':'');
                  opt.dataset.value=q;
                  opt.innerHTML='<span class="bpx-player-ctrl-quality-text">'+name+'</span><i class="bpx-player-ctrl-quality-badge">'+badge+'</i>';
                  opt.onclick=()=>{
                    choices.querySelector('.bpx-state-active')?.classList.remove('bpx-state-active');
                    opt.classList.add('bpx-state-active'); window.changed.push(q);
                  };
                }
                const dm=root.appendChild(document.createElement('div'));
                dm.className='bpx-player-dm-switch';dm.innerHTML='<input type="checkbox">';
              }
              const v=document.querySelector('video'), t=Number(new URL(location.href).searchParams.get('t'));
              if(t>0) v.addEventListener('loadedmetadata',()=>{v.currentTime=t;},{once:true});
              v.loop=!['later-auto','autonext','queue','continuity','during-dialog','replay'].includes('{{Environment.GetEnvironmentVariable("BILI_TEST_CASE")}}');
            </script>
            """;
    }
}

internal sealed partial class Shell
{
    async Task StalledPlayerCheck()
    {
        mutedForCheck = true;
        OpenItem(List.Items.First());
        await Until(() => web?.View != null);
        await Task.Delay(1800);
        AssertQA(!canDetach && !shownStream, "an empty player document is not reported as a video");
        await Until(() => playerWork == null, 29000);
        AssertQA(web == null && playerNotice.Length > 0 &&
            Descendant<Button>(screen!, b => AutomationProperties.GetName(b) == "重试") != null,
            "an uninitialized player is replaced with an accessible retry action");
    }

    async Task ChannelChecks()
    {
        ChooseTopic(2, false);
        await Until(() => !fetching, 25000);
        AssertQA(List.Items.Count > 0 && !List.Stale && List.Notice == "", "games opens public cards without a rank endpoint error");
        string id = List.Items[0].Id;
        for (int i = 1; i <= 7; i++)
            ChooseTopic(i, false);
        await Until(() => !fetching, 25000);
        AssertQA(List.TopicIndex == 7 && List.Items.Count > 0 && !List.Stale, "rapid changes display only the final section");
        ChooseTopic(2, false);
        AssertQA(!fetching && List.Items.FirstOrDefault()?.Id == id, "return to a recent section does not send another request");
        await Capture("games");
    }

    async Task StationChecks(string scenario)
    {
        mutedForCheck = true;
        OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "站内播放器回归视频" }, 12);
        await Until(() => shownStream || playerWork == null, 32000);
        AssertQA(shownStream && web?.View != null, "online player opens");
        var current = web!;
        await Task.Delay(2200);
        if (scenario == "sound")
        {
            const string quiet = "(()=>{const v=document.querySelector('video,bwp-video');return !!v&&(v.muted||v.volume===0)})()";
            async Task SoundInfo(string name)
            {
                LogTest(name + " desktop muted " + current.IsQuiet + " " + await current.View!.ExecuteScriptAsync("""
                    Array.from(document.querySelectorAll('#bilibili-player video,#bilibili-player bwp-video'),
                      v=>[v.muted,v.volume,v.paused,v.readyState,v.currentTime,v.videoWidth])
                    """));
            }
            AssertQA(HandlePlayerKey(VirtualKey.M), "online mute key handled");
            await Task.Delay(400);
            await CheckMotion("unmuted video");
            AssertQA(current.View!.IsMuted && await current.View.ExecuteScriptAsync(quiet) == "false", "M unmutes playback under the independent silent QA guard");
            await current.View.ExecuteScriptAsync("document.querySelector('video,bwp-video').volume=.42");
            await Task.Delay(240);
            await current.View.ExecuteScriptAsync("document.querySelector('video,bwp-video').volume=0");
            await Task.Delay(220);
            HandlePlayerKey(VirtualKey.M);
            await Task.Delay(400);
            AssertQA(!current.IsQuiet && await current.View.ExecuteScriptAsync(quiet) == "false", "unmute from zero recovers nonzero volume");
            AssertQA(await current.View.ExecuteScriptAsync("Math.round(100*document.querySelector('video,bwp-video').volume)") == "42",
                "online unmute restores the previously selected nonzero volume");
            await current.View.ExecuteScriptAsync("document.querySelector('#bilibili-player .bpx-player-ctrl-volume-icon')?.click()");
            await Task.Delay(400);
            AssertQA(current.IsQuiet && await current.View.ExecuteScriptAsync(quiet) == "true" &&
                AutomationProperties.GetName(soundButton!).StartsWith("取消静音", StringComparison.Ordinal),
                "station player mute updates the desktop button");
            await RevealChecks();
            var speaker = soundButton!;
            int clicks = 0;
            speaker.Click += (_, _) => clicks++;
            await SoundInfo("before desktop unmute");
            LogTest($"Web revision {current.MediaRevision}, button visible={speaker.IsLoaded} enabled={speaker.IsEnabled}");
            var unmuteWatch = System.Diagnostics.Stopwatch.StartNew();
            InvokeButton(speaker);
            await Until(() => clicks > 0 && !current.IsQuiet &&
                AutomationProperties.GetName(soundButton!).StartsWith("静音", StringComparison.Ordinal), 3000);
            LogTest($"Unmute state synchronized after {unmuteWatch.ElapsedMilliseconds} ms");
            await Task.Delay(400);
            await SoundInfo("after desktop unmute");
            LogTest($"Web revision {current.MediaRevision}, clicks {clicks}, current button {speaker == soundButton}, name {AutomationProperties.GetName(soundButton!)}");
            AssertQA(clicks == 1 && !current.IsQuiet && await current.View.ExecuteScriptAsync(quiet) == "false" &&
                AutomationProperties.GetName(soundButton!).StartsWith("静音", StringComparison.Ordinal),
                "desktop button unmutes the same site player");
            ToggleMini();
            await Task.Delay(500);
            await SoundInfo("before mini mute");
            mini!.PlayerKey!(VirtualKey.M, false);
            await Until(() => current.IsQuiet, 3000);
            await Task.Delay(350);
            await SoundInfo("after mini mute");
            AssertQA(current.IsQuiet && await current.View.ExecuteScriptAsync(quiet) == "true", "M mutes the same page in the floating window");
            RestoreMain();
            await Task.Delay(420);
            AssertQA(await current.View.ExecuteScriptAsync(quiet) == "true", "restoring from mini keeps mute state");
            EndPlayback();
            mutedForCheck = false;
            SetPreference(prefs with
            {
                Muted = false
            });
            OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "默认声音测试" });
            await Until(() => web?.SoundReady == true, 22000);
            await Task.Delay(1000);
            LogTest("automatic sound " + await web!.StateAsync());
            AssertQA(!web.IsQuiet && web.View!.IsMuted && await web.View.ExecuteScriptAsync(quiet) == "false", "unmuted preference reaches the player with output silenced in QA");
            await CheckMotion("default sound on");
            EndPlayback();
            return;
        }
        AssertQA(current.View!.Source.StartsWith("https://www.bilibili.com/video/", StringComparison.Ordinal), "video opens in the official first-party player");
        await WebCapture("station");
        await CheckMotion("official page");
        AssertQA(await current.View.ExecuteScriptAsync("""
            (() => {
                const v=document.querySelector('video,bwp-video'), r=v?.getBoundingClientRect();
                return !!r && r.top<3 && r.left<3 && r.width>=innerWidth-3 && r.height>=innerHeight-3
                    && !!document.querySelector('.bpx-player-ctrl-quality-menu-item')
                    && !document.body.innerText.includes('进入哔哩哔哩，观看更高清') && v.currentTime>=11;
            })()
            """) == "true", "native quality selector, fitted picture and timestamp without external preview prompt");
        async Task InspectQuality(string label)
        {
            LogTest(label + " " + await current.View.ExecuteScriptAsync("""
                (() => {
                  const v = document.querySelector('#bilibili-player video,#bilibili-player bwp-video');
                  const item=document.querySelector('.bpx-player-ctrl-quality-menu-item[data-value="0"]');
                  return [v?.paused,v?.currentTime,v?.videoHeight,item?.className, item?.textContent.trim().slice(0,24),
                    document.querySelector('.bpx-player-ctrl-quality-result')?.textContent.trim().slice(0,24),
                    [...document.querySelectorAll('.bili-mini-mask, .bili-mini-login, [role=dialog][aria-modal=true]')]
                        .some(e => e.getClientRects().length && getComputedStyle(e).visibility!=='hidden')];
                })()
                """));
        }
        await InspectQuality("before switching");
        await RevealChecks();
        var quality = Descendant<Button>(CurrentControls, b => AutomationProperties.GetName(b).Contains("清晰度"));
        AssertQA(quality is { IsLoaded: true, ActualWidth: > 0 }, "desktop quality control is available on the playback bar");
        await RevealChecks();
        InvokeButton(quality!);
        await Until(() => qualityFlyout?.IsOpen == true);
        await Task.Delay(280);
        var panel = (StackPanel)qualityFlyout!.Content;
        var choices = panel.Children.OfType<Button>().ToList();
        AssertQA(!qualityFlyout.ShouldConstrainToRootBounds && choices.Count >= 2 &&
            choices.Any(b => AutomationProperties.GetName(b).Contains("自动")), "native menu lists the site's current selections above the WebView");
        LogTest("offered: " + string.Join(" / ", choices.Select(b => AutomationProperties.GetName(b))));
        var ordinary = choices.FirstOrDefault(b => AutomationProperties.GetName(b).StartsWith("360P", StringComparison.Ordinal));
        if (ordinary != null)
        {
            LogTest("before: " + string.Join(" / ", (await current.QualitiesAsync()).Select(q => q.Name + " " + q.Value + (q.Selected ? "*" : ""))));
            await current.View.ExecuteScriptAsync("""
                window.__qualityLog=[];
                window.__qualityTimes=[];
                const sample=document.querySelector('#bilibili-player video,#bilibili-player bwp-video');
                const moment=label=>window.__qualityTimes.push([label,sample?.currentTime,sample?.videoHeight]);
                sample?.addEventListener('resize',()=>moment('media resize'));
                document.addEventListener('click',e=>{
                    const item=e.target.closest('.bpx-player-ctrl-quality-menu-item');
                    if(item){window.__qualityLog.push(item.dataset.value); moment(item.dataset.value);}
                },true);
                """);
            InvokeButton(ordinary);
            await Until(() => qualityFlyout == null);
            AssertQA(await current.View.ExecuteScriptAsync("window.__qualityLog.join(',')") == "\"16\"", "desktop 360P selects the matching offered control exactly once");
            VideoQuality? applied = null;
            for (int attempt = 0; attempt < 28; attempt++)
            {
                await Task.Delay(400);
                applied = (await current.QualitiesAsync()).FirstOrDefault(q => q.Selected);
                if (applied is { Value: > 0 } && AutomationProperties.GetName(quality!).Contains(applied.Name))
                    break;
            }
            LogTest("selected by site " + applied?.Name);
            AssertQA(applied is { Value: > 0 } && AutomationProperties.GetName(quality!).Contains(applied.Name),
                "toolbar reflects the actual selected site quality including provider adjustments");
            await WebCapture("quality-selected");
            await CheckMotion("stable manual selection");
            await InspectQuality("after manual selection");
            LogTest("stable choice " + (await current.QualitiesAsync()).FirstOrDefault(q => q.Selected)?.Name);
            await RevealChecks();
        InvokeButton(quality!);
            await Until(() => qualityFlyout?.IsOpen == true);
            await Task.Delay(260);
            var automatic = ((StackPanel)qualityFlyout!.Content).Children.OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b).StartsWith("自动", StringComparison.Ordinal));
            AssertQA(automatic != null, "automatic quality can be selected again after manual playback");
            InvokeButton(automatic!);
            await Until(() => qualityFlyout == null);
            for (int attempt = 0; attempt < 30; attempt++)
            {
                await Task.Delay(450);
                var reported = (await current.QualitiesAsync()).FirstOrDefault(q => q.Selected);
                var title = AutomationProperties.GetName(quality!);
                if (attempt % 5 == 0)
                    LogTest("auto from site " + reported?.Name + " (" + reported?.Value + "), desktop " + title);
                if (reported?.Value == 0 && title.Contains("自动"))
                    break;
            }
            await InspectQuality("after automatic selection");
            LogTest("Quality switch timing " + await current.View.ExecuteScriptAsync("window.__qualityTimes.slice(0,12)"));
            AssertQA(await current.View.ExecuteScriptAsync("window.__qualityLog.join(',')") == "\"16,0\"", "manual and automatic selections reach the site exactly once each");
            AssertQA(AutomationProperties.GetName(quality!).Contains("自动"), "quality toolbar returns to automatic after a manual choice");
        }
        await CheckMotion("after quality selection");
        await Capture("station-layout");
    }

    async Task CloudChecks()
    {
        var local = Item.Local(SamplePath);
        db.Add(PageId.History, local);
        db.Add(PageId.Later, local);
        var profile = account!.Begin();
        var user = new Viewer(12345, "本机测试", "");
        account.Commit(profile, new AccountStatus(LoginState.Verified, user));
        AcceptViewer(user);
        BrowserContext.LibraryFixture = u => u.Contains("/toview/web") ?
            """{"code":0,"data":{"list":[{"bvid":"BV1xx411c7mD","title":"账号稍后再看","owner":{"name":"测试用户"}}]}}""" :
            u.Contains("max=333") ?
            """{"code":0,"data":{"list":[{"title":"第二页","history":{"business":"archive","bvid":"BV1zz411c7mD"}}]}}""" :
            """{"code":0,"data":{"list":[{"title":"跨设备播放","duration":102,"progress":33,"history":{"business":"archive","bvid":"BV1yy411c7mD","page":2}}],"cursor":{"max":333,"view_at":1717286331,"business":"archive"}}}""";
        Navigate(PageId.Later);
        AssertQA(List.Items.All(i => i.Kind != MediaKind.File), "signed-in watch later never presents local records as account items");
        await Until(() => !fetching, 22000);
        LogTest("Watch later " + List.Items.Count + " " + List.Notice);
        AssertQA(List.Items.Single().Title == "账号稍后再看" && db.Library(PageId.Later).Single().Kind == MediaKind.File, "named profile collection stays separate from SQLite");
        await Capture("account-later");
        OpenAccountPage();
        await Until(() => libraryWindow?.Content is Grid panel &&
            Descendant<TextBlock>(panel, text => text.Text == "www.bilibili.com") != null, 26000);
        AssertQA(libraryWindow?.Page == PageId.Later, "official management view opens inside the app");
        libraryWindow!.Close();
        await Until(() => libraryWindow == null && !fetching, 22000);
        AssertQA(List.Items.Single().Title == "账号稍后再看", "closing management refreshes the signed-in page");
        Navigate(PageId.History);
        await Until(() => !fetching, 22000);
        AssertQA(List.Items.Single().Page == 2 && List.HasMore && List.Items[0].Title == "跨设备播放", "account history opens the saved episode and offers another page");
        AssertQA(advance != null && AutomationProperties.GetName(advance) == "刷新", "account history has no local clear command");
        LoadPage(true, false);
        await Until(() => !fetching, 22000);
        AssertQA(List.Items.Count == 2 && !List.HasMore, "cursor appends another account history page");
        await Capture("account-history");
        AssertQA(Actions(List.Items[0]).Items.OfType<MenuFlyoutItem>().All(i => i.Text != "移除这条记录"), "account card cannot delete local history");
        OpenAccountPage();
        await Until(() => libraryWindow?.Content is Grid panel &&
            Descendant<TextBlock>(panel, text => text.Text == "www.bilibili.com") != null, 26000);
        AssertQA(libraryWindow?.Page == PageId.History, "history management supports the official history redirect");
        libraryWindow!.Close();
        await Until(() => libraryWindow == null && !fetching, 22000);
        LoadPage(true, false);
        await Until(() => !fetching, 22000);
        search.Text = "第二";
        RunSearch();
        AssertQA(List.Items.Single().Title == "第二页", "search filters account data instead of querying the local store");
        search.Text = "";
        RunSearch();
        await Until(() => Descendant<Button>(filterRow!, b => AutomationProperties.GetName(b) == "本机")?.ActualWidth > 0);
        var localButton = Descendant<Button>(filterRow!, b => AutomationProperties.GetName(b) == "本机");
        InvokeButton(localButton ?? throw new Exception("missing local records tab"));
        await Until(() => !fetching && List.Items.Any(x => x.Kind == MediaKind.File));
        AssertQA(List.Items.Single().Kind == MediaKind.File, "explicit local tab retains existing local history");
        var collection = BrowserContext.LibraryFixture;
        bool limitedRead = false;
        BrowserContext.LibraryFixture = _ => { limitedRead = true; return """{"code":-352}"""; };
        // Returning within 15 seconds may reuse the earlier successful page.
        // Explicitly refresh to exercise the replacement response.
        Navigate(PageId.Later);
        if (!fetching) RefreshPage();
        await Until(() => !fetching, 22000);
        AssertQA(limitedRead && List.Notice != "" && List.Items.All(i => i.Kind != MediaKind.File), "blocked account response cannot fall back to local history");
        BrowserContext.LibraryFixture = _ => """{"code":0,"data":{"list":[]}}""";
        RefreshPage();
        await Until(() => !fetching, 22000);
        AssertQA(List.Notice == "" && List.Items.Count == 0, "valid empty account overrides all older pages");
        BrowserContext.LibraryFixture = collection;
        Navigate(PageId.History);
        await Until(() => !fetching, 22000);
        Navigate(PageId.Later);
        if (!fetching) RefreshPage();
        await Until(() => !fetching, 22000);
        AssertQA(List.Items.Count == 1 && pages[PageId.History].Personal.Count > 0, "both account pages have records before session expiration");
        BrowserContext.LibraryFixture = null;
        RefreshPage();
        await Until(() => !fetching, 22000);
        AssertQA(List.Notice.Contains("登录") && List.Items.All(i => i.Kind != MediaKind.File), "actual guest endpoint rejects the simulated profile");
        AssertQA(List.Items.Count == 0 && pages[PageId.History].Personal.Count == 0 && pages[PageId.History].Cursor == null,
            "an expired session immediately hides personal items and pagination on both pages");
        AssertQA(viewer == null && HasProfile && db.Contains(PageId.History, local), "expiration marks the account pending verification and preserves local history");
        await ClearProfileAsync();
        AssertQA(pages[PageId.Later].Items.Concat(pages[PageId.History].Items).All(i => i.Kind == MediaKind.File), "logout purges account items from both page states");
        AssertQA(db.Contains(PageId.Later, local) && db.Contains(PageId.History, local), "account requests leave offline records intact");
    }
}
#endif
