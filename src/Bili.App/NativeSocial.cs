using Windows.Media.Playback;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    sealed class NativeSocialSession(Item item, long cid, BrowserContext browser, long uid)
    {
        public readonly Item Video = item;
        public readonly long Cid = cid, Uid = uid, Started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        public readonly BrowserContext Browser = browser;
        public ReactionState? State;
        public bool Busy, ReportingFailed;
        public Task InitialRead = Task.CompletedTask;
        public int Reported = -2;
        public long NextReport;
    }

    NativeSocialSession? social;
    Task historyTail = Task.CompletedTask;
    CancellationTokenSource socialLifetime = new();

    bool SameAccount(NativeSocialSession s) => HasProfile && account!.Profile == s.Browser.Profile && viewer?.Id == s.Uid;

    void StartNativeSocial()
    {
        if (nativeStream == null || now == null || playerWork == null) return;
        if (commentRequest == null) StartNativeComments();
        if (social != null) return;
        if (!HasProfile || viewer == null || nativeStream.Profile != account!.Profile || now.Aid <= 0 ||
            now.Parts.FirstOrDefault(p => p.Number == now.Page) is not { Cid: > 0 } part) return;
        var s = social = new NativeSocialSession(now, part.Cid, PlaybackContext(), viewer.Id);
        s.InitialRead = LoadNativeState(s, playerWork.Token, defer:true);
        ReportNativePosition();
    }

    async Task LoadNativeState(NativeSocialSession s, CancellationToken token, bool defer = false)
    {
        try
        {
            if (defer) await Task.Delay(400, token);
            var state = await s.Browser.RelationAsync(Handle, s.Video.Aid, token);
            if (s != social || token.IsCancellationRequested || !SameAccount(s)) return;
            s.State = state;
            RefreshReactions();
        }
        catch (Exception) { /* A user action retries the read before any mutation. */ }
    }

    async Task NativeAction(int index)
    {
        if (modal || closing || endingSession || nativeStream == null || now == null || !shownStream) return;
        if (!HasProfile || viewer == null) { AccountClick(accountButton); return; }
        if (social is not { } s || !SameAccount(s) || playerWork == null)
        {
            var current = now;
            if (nativeStream.Profile == account!.Profile) { Toast("互动状态尚未就绪，请稍后重试"); return; }
            if (await Ask("用当前账号重新播放？", "重新载入会保留播放进度。请在加载后再次点击所需操作。", "重新加载") &&
                current == now && HasProfile) OpenItem(current, RetryPosition(), keepWindow:true);
            return;
        }
        if (s.Busy) return;
        s.Busy = true;
        RefreshReactions();
        var token = playerWork.Token;
        bool Active() => !closing && !token.IsCancellationRequested && s == social && SameAccount(s);
        try
        {
            if (index != 3) await s.InitialRead;
            if (!Active()) return;
            var aid = s.Video.Aid;
            VideoPost post;
            string result;
            ReactionState? next = null;
            if (index == 3)
            {
                int ms = (int)(media?.PlaybackSession.Position.TotalMilliseconds ?? 0);
                var input = new TextBox { MaxLength = 100, PlaceholderText = "输入弹幕内容", MinWidth = 300 };
                if (await Dialog("发送弹幕 · " + Display.Duration(ms / 1000), input, "发送") != ContentDialogResult.Primary ||
                    !Active() || input.Text.Trim() is not { Length: > 0 } message) return;
                post = VideoPost.Comment(aid, s.Cid, ms, message);
                result = "弹幕已提交，显示时间以 B 站审核为准";
            }
            else if (index == 2)
            {
                var folders = await s.Browser.VideoFoldersAsync(Handle, s.Uid, aid, token);
                if (!Active()) return;
                if (folders.Length == 0) { Toast("请先在 B 站创建收藏夹"); return; }
                var list = Stack(4);
                var choices = folders.Select(f => new CheckBox { Content = f.Title, IsChecked = f.Selected, Tag = f.Id }).ToArray();
                foreach (var option in choices) list.Children.Add(option);
                var view = new ScrollViewer { Content = list, MaxHeight = 330, MinWidth = 280 };
                if (await Dialog("选择收藏夹", view, "保存") != ContentDialogResult.Primary || !Active()) return;
                var selected = choices.Where(b => b.IsChecked == true).Select(b => (long)b.Tag).ToArray();
                if (selected.SequenceEqual(folders.Where(f => f.Selected).Select(f => f.Id))) return;
                post = VideoPost.Favorite(aid, folders, selected);
                next = s.State is { } prior ? prior with { Saved = selected.Length > 0 } : null;
                result = selected.Length > 0 ? "收藏夹已更新" : "已取消收藏";
            }
            else
            {
                var state = s.State ?? await s.Browser.RelationAsync(Handle, aid, token);
                if (!Active()) return;
                s.State = state;
                if (index == 0)
                {
                    post = VideoPost.Like(aid, !state.Liked);
                    next = state with { Liked = !state.Liked };
                    result = next.Liked ? "已点赞" : "已取消点赞";
                }
                else
                {
                    int remaining = (s.Video.Copyright == 2 ? 1 : 2) - state.Coins;
                    if (remaining <= 0) { Toast("这条视频已投满"); return; }
                    var amount = new ComboBox { ItemsSource = remaining == 2 ? new[] { "1 枚硬币", "2 枚硬币" } : new[] { "1 枚硬币" }, SelectedIndex = 0 };
                    var panel = Stack(12, false, Text(s.Video.Title, 14, Body, false, 2), amount,
                        Text("确认后将扣除所选硬币，无法撤回。", 13, Subtle, false, 0));
                    if (await Dialog("确认投币", panel, "确认投币") != ContentDialogResult.Primary || !Active()) return;
                    int count = amount.SelectedIndex + 1;
                    if (count < 1 || count > remaining) return;
                    post = VideoPost.Coin(aid, count);
                    next = state with { Coins = state.Coins + count };
                    result = $"已投 {count} 枚硬币";
                }
            }
            if (!Active()) return;
            await s.Browser.SubmitAsync(Handle, s.Uid, post, token);
            if (!Active()) return;
            if (index != 3)
            {
                s.State = next;
                if (next == null) await LoadNativeState(s, token);
            }
            if (Active()) Toast(result);
        }
        catch (Exception ex)
        {
            if (!Active()) return;
            if (index != 3) s.State = null;
            Toast(ex is CatalogError ? ex.Message : "操作结果未确认，请核对账号状态后再试");
        }
        finally
        {
            s.Busy = false;
            if (Active()) RefreshReactions();
        }
    }

    // Serialize final and periodic updates across rapid part/quality changes.
    // The last sample outlives its renderer, but never its account.
    void ReportNativePosition(bool flush = false, bool finished = false)
    {
        if (social is not { } s || !SameAccount(s) || !prefs.SyncNativeHistory || !watching ||
            completed || s.ReportingFailed || media?.PlaybackSession is not { } session) return;
        long tick = Environment.TickCount64;
        if (!flush && (tick < s.NextReport || session.PlaybackState != MediaPlaybackState.Playing)) return;
        int pos = finished ? -1 : (int)session.Position.TotalSeconds;
        if (pos == s.Reported || pos == 0 || pos is < -1 or > 604800) return;
        s.Reported = pos;
        s.NextReport = tick + 15000;
        historyTail = WriteHistoryAsync(historyTail, s, pos, socialLifetime.Token);
    }

    async Task WriteHistoryAsync(Task prior, NativeSocialSession s, int seconds, CancellationToken token)
    {
        try
        {
            await prior;
            if (token.IsCancellationRequested || !SameAccount(s) || !prefs.SyncNativeHistory || s.ReportingFailed ||
                s.Reported != seconds) return;
            await s.Browser.SubmitAsync(Handle, s.Uid, VideoPost.History(s.Video.Aid, s.Cid, seconds, s.Started), token);
            if (!closing && SameAccount(s)) pages[PageId.History].FreshUntil = 0;
        }
        catch (Exception)
        {
            s.ReportingFailed = true;
            if (!closing && !token.IsCancellationRequested && s == social && SameAccount(s))
                Toast("本次账号历史同步失败，可在账号菜单刷新登录状态");
        }
    }

    async Task EndNativeReports(bool shutdown)
    {
        if (shutdown) await Task.WhenAny(historyTail, Task.Delay(1800));
        var previous = socialLifetime;
        socialLifetime = new CancellationTokenSource();
        previous.Cancel();
        await Task.WhenAny(historyTail, Task.Delay(500));
        previous.Dispose();
    }
}
