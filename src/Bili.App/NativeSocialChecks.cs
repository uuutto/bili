#if BILI_QA
using Microsoft.Web.WebView2.Core;
using System.Text;
using System.Text.Json;

namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
    internal static readonly List<string> SocialCalls = [];
    internal static int SocialResult;
    internal static int LastProgress;
    internal static bool BadPost;
    static void AttachSocialFixture(CoreWebView2Environment env, WebView web)
    {
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += (_,e) =>
        {
            var uri = new Uri(e.Request.Uri);
            string response = "{}";
            if (uri.Host == "test-session.invalid")
            {
                if (uri.AbsolutePath == "/x/web-interface/nav")
                    response = """{"code":0,"data":{"isLogin":true,"mid":12345,"uname":"fixture"}}""";
                if (e.Request.Method == "POST")
                {
                    using var stream = e.Request.Content.AsStreamForRead();
                    using var reader = new StreamReader(stream);
                    string form = reader.ReadToEnd();
                    var fields = form.Split('&').Select(f => f.Split('=', 2)).Where(f => f.Length == 2)
                        .ToDictionary(f => f[0], f => Uri.UnescapeDataString(f[1]));
                    BadPost |= fields.GetValueOrDefault("csrf") != "fixture";
                    if (uri.AbsolutePath.EndsWith("/heartbeat"))
                        BadPost |= !int.TryParse(fields.GetValueOrDefault("played_time"), out LastProgress) ||
                            !fields.ContainsKey("cid");
                    if (uri.AbsolutePath.EndsWith("/dm/post"))
                        BadPost |= fields.GetValueOrDefault("msg") != "test+&+sample" && fields.GetValueOrDefault("msg") != "test & sample";
                    SocialCalls.Add(uri.AbsolutePath);
                    response = "{\"code\":" + SocialResult + "}";
                }
            }
            var data = new MemoryStream(Encoding.UTF8.GetBytes(response));
            e.Response = env.CreateWebResourceResponse(data.AsRandomAccessStream(), 200, "OK",
                $"Content-Type: application/json\r\nCache-Control: no-store\r\nContent-Length: {data.Length}\r\n");
        };
        var manager = web.Profile.CookieManager;
        var marker = manager.CreateCookie("bili_jct", "fixture", "test-session.invalid", "/");
        marker.IsSecure = true;
        marker.IsHttpOnly = false;
        manager.AddOrUpdateCookie(marker);
    }
}

internal sealed partial class Shell
{
    async Task CheckNativeSocial()
    {
        mutedForCheck = true;
        var profile = account!.Begin();
        var user = new Viewer(12345, "fixture", "");
        account.Commit(profile, new AccountStatus(LoginState.Verified, user));
        AcceptViewer(user);
        SetPreference(prefs with { NativeVod = true, VideoDanmaku = true, StoreHistory = false });
        BrowserContext.LibraryFixture = url => url.Contains("/relation?") ?
            """{"code":0,"data":{"like":false,"coin":0,"favorite":false}}""" :
            url.Contains("list-all?") ? """{"code":0,"data":{"list":[{"id":101,"title":"A","fav_state":0}]}}""" : null;
        OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "native fixture" }, allowResume:false);
        await Until(() => social?.State != null, 23000);
        var player = media;
        AssertQA(player != null && web == null && watchDetails?.Reactions?.Length == 3, "three reactions on native player");
        await Until(() => nativeComments?.Layer.Children.Count > 0, 15000);
        AssertQA(nativeComments!.Layer.Parent == screen && !nativeComments.Layer.IsHitTestVisible, "real public bullets overlay native picture without intercepting taps");
        await ToggleComments();
        AssertQA(nativeComments == null && !sessionComments, "native comments stop");
        await ToggleComments();
        await Until(() => nativeComments != null);
        ToggleMini();
        await Until(() => miniMode && nativeComments!.Layer.Parent == mini?.Surface);
        ToggleMini();
        await Until(() => !miniMode && nativeComments!.Layer.Parent == screen);
        AssertQA(player == media, "comments follow mini without replacing player");
        var calls = BrowserContext.SocialCalls;
        LogTest("like");
        InvokeButton(watchDetails!.Reactions![0]);
        await Until(() => calls.Any(x => x.EndsWith("/like")) && !social!.Busy);
        AssertQA(social!.State?.Liked == true, "like acknowledged");
        await NativeAction(0);
        AssertQA(social.State?.Liked == false, "unlike acknowledged");
        async Task Confirm(int index, Action? edit = null, bool cancel = false)
        {
            var action = NativeAction(index);
            await Until(() => currentDialog?.IsLoaded == true);
            await Task.Delay(300);
            edit?.Invoke();
            if (cancel) currentDialog!.Hide();
            else InvokeButton(Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton")!);
            await action;
        }
        await Confirm(1,cancel:true);
        AssertQA(!calls.Any(x => x.EndsWith("/coin/add")), "cancel never submits coins");
        await Confirm(1);
        AssertQA(calls.Count(x => x.EndsWith("/coin/add")) == 1 && social.State?.Coins == 1, "one confirmed coin request");
        await Confirm(2, () => Descendant<CheckBox>(currentDialog!, _ => true)!.IsChecked = true);
        AssertQA(calls.Any(x => x.EndsWith("/resource/deal")) && social.State?.Saved == true, "selected folder saved");
        await Confirm(3, () => Descendant<TextBox>(currentDialog!, _ => true)!.Text = "test & sample");
        AssertQA(calls.Any(x => x.EndsWith("/dm/post")), "explicit send only");
        transport!.Seek(76);
        await Until(() => player!.PlaybackSession.Position.TotalSeconds > 76.6);
        transport.Toggle();
        await Until(() => social.Reported >= 76);
        await historyTail;
        AssertQA(!social.ReportingFailed && calls.Any(x => x.EndsWith("/heartbeat")), "pause flushes native history independently of local history");
        AssertQA(!BrowserContext.BadPost && BrowserContext.LastProgress == social.Reported,
            "test browser supplied form protection and actual playback seconds");
        BrowserContext.LibraryFixture = url => url.Contains("/history/cursor") ? JsonSerializer.Serialize(new
        {
            code = 0, data = new { list = new[] { new { title = "history", duration = 186, progress = BrowserContext.LastProgress,
                history = new { bvid = social.Video.Id, page = social.Video.Page, business = "archive" } } } }
        }) : null;
        var history = await ReadPersonalAsync(PlaybackContext(), PageId.History, null, lifetime.Token);
        AssertQA(history.Entries.Single().Seconds == social.Reported &&
            history.Entries[0].Media.PartKey == social.Video.PartKey, "history read returns same part and resume point");
        ReportNativePosition(flush:true, finished:true);
        await historyTail;
        AssertQA(BrowserContext.LastProgress == -1, "completed report sent to test account");
        SetPreference(prefs with { SyncNativeHistory = false });
        int saved = social.Reported;
        transport.Seek(93);
        await Task.Delay(450);
        ReportNativePosition(true);
        AssertQA(saved == social.Reported, "cloud opt-out suppresses progress");
        int submitted = calls.Count;
        try
        {
            await social.Browser.SubmitAsync(Handle, 444, VideoPost.Like(social.Video.Aid, true), lifetime.Token);
            throw new Exception("wrong account accepted");
        }
        catch (CatalogError) { AssertQA(calls.Count == submitted, "UID mismatch prevents submission"); }
        BrowserContext.SocialResult = -400;
        await NativeAction(0);
        AssertQA(social.State == null && player == media && web == null, "failed write does not claim success or replace renderer");
        BrowserContext.LibraryFixture = null;
        await ClearProfileAsync();
        AssertQA(nativeComments == null && social == null && media == null, "logout releases signed native session");
        AssertQA(!HasProfile && account.Profile == null, "native logout clears selected test profile");
    }
}
#endif
