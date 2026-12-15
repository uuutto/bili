#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    int discussionReads;
    bool delayDiscussion;

    async Task CheckDiscussion(bool online)
    {
        mutedForCheck = true;
        SetPreference(prefs with { NativeVod = online, SyncNativeHistory = false });
        int served = 0;
        if (online)
        {
            OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "discussion check" }, allowResume:false);
            await Until(() => media != null && shownStream && watching, 22000);
        }
        else
        {
            var user = new Viewer(12345, "fixture", "");
            account!.Commit(account.Begin(), new AccountStatus(LoginState.Verified, user));
            AcceptViewer(user);
            BrowserContext.LibraryFixture = url =>
            {
                if (!url.Contains("/x/v2/reply")) return null;
                served++;
                string message = url.Contains("root=") ? "Thread fixture" : url.Contains("sort=0") ? "Latest fixture" : "Top fixture";
                return $$$"""
                    {"code":0,"data":{"page":{"num":1,"size":20,"count":1},"replies":[
                      {"rpid":91,"mid":1,"rcount":3,"member":{"uname":"Bee"},"content":{"message":"{{{message}}}"}} ]}}
                    """;
            };
            await FixtureStart();
        }
        await Until(() => discussionButton is { IsEnabled:true, IsLoaded:true });
        string? Caption() => (discussionButton!.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text;
        AssertQA(Caption() == "评论区", "collapsed caption on first open");
        var rail = nextBox;
        var original = media;
        var host = web;
        if (host != null)
        {
            await host.ProbePlayer("void fetch('https://api.bilibili.com/x/v2/reply?type=1&oid=0',{mode:'no-cors'}).catch(()=>{})");
            await Until(() => host.SuppressedDiscussionReads > 0);
            AssertQA(host.SuppressedDiscussionReads == 1, "embedded page prefetch answered locally");
        }
        (rail?.Child as ScrollViewer)?.ChangeView(null, 300, null, true);
        await Task.Delay(750);
        AssertQA(discussion == null && discussionReads == 0 && served == 0, "no panel or reads on opening, scrolling and playback");
        InvokeButton(discussionButton!);
        Button? Entry(string name) => discussion == null ? null :
            Descendant<Button>(discussion.Panel, b => AutomationProperties.GetName(b) == name && b.IsLoaded);
        await Until(() => Entry("点赞评论") != null || Entry("取消评论点赞") != null, 20000);
        AssertQA(discussionReads == 1 && (online || served == 1), "one click makes exactly one read");
        AssertQA(media == original && web == host && nextBox?.Visibility != Visibility.Visible, "panel leaves player intact and parks rail");
        AssertQA(Caption() == "收起评论区", "expanded caption");
        await Capture("open", discussion!.Panel);
        if (!online)
        {
            var normalSize = AppWindow.Size;
            AppWindow.Resize(new SizeInt32((int)(610 * Scale), (int)(660 * Scale)));
            await Until(() => Grid.GetRow(discussion!.Panel) == 2 && discussion.Panel.ActualWidth > 300);
            AssertQA(discussionReads == 1 && screen!.ActualWidth > 300, "narrow layout moves below player without another read");
            await Capture("narrow", playHost);
            AppWindow.Resize(normalSize);
            await Until(() => Grid.GetRow(discussion!.Panel) == 1 && Entry("最新") != null);
            InvokeButton(Entry("最新")!);
            await Until(() => Descendant<TextBlock>(discussion!.Panel, b => b.Text == "Latest fixture") != null);
            AssertQA(served == 2, "sort changes only on click");
            InvokeButton(Entry("查看 3 条回复")!);
            await Until(() => Descendant<TextBlock>(discussion!.Panel, b => b.Text == "Thread fixture") != null);
            AssertQA(served == 3, "thread loaded on demand");
            InvokeButton(Entry("点赞评论")!);
            await Until(() => Entry("取消评论点赞") != null);
            AssertQA(BrowserContext.SocialCalls.Count(x => x.EndsWith("/reply/action")) == 1, "like uses isolated test profile");
            InvokeButton(Entry("回复")!);
            await Until(() => currentDialog?.IsLoaded == true);
            await Task.Delay(350);
            Descendant<TextBox>(currentDialog!, _ => true)!.Text = "test";
            InvokeButton(Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton")!);
            await Until(() => BrowserContext.SocialCalls.Any(x => x.EndsWith("/reply/add")));
            AssertQA(!BrowserContext.BadPost, "explicit comment submission to test domain");
        }
        InvokeButton(discussionButton!);
        await Until(() => discussion == null);
        AssertQA(Caption() == "评论区", "collapsed caption after closing");
        AssertQA(nextBox == rail && rail?.Visibility == Visibility.Visible, "closing restores the same rail");
        int reads = discussionReads;
        await Task.Delay(450);
        AssertQA(discussionReads == reads, "no refresh after close");
        if (!online)
        {
            delayDiscussion = true;
            InvokeButton(discussionButton!);
            await Until(() => discussionReads == reads + 1 && Entry("关闭评论区") != null);
            InvokeButton(Entry("关闭评论区")!);
            await Until(() => discussion == null);
            await FixtureStart(2);
            await Task.Delay(5200);
            AssertQA(discussion == null && served == 3 && discussionReads == reads+1, "late response cancelled and new part starts closed");
        }
        EndPlayback();
        AssertQA(discussion == null && discussionButton == null, "player release removes panel and button");
    }
}
#endif
