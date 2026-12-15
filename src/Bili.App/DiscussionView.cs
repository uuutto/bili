namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
    public async Task<DiscussionPage> DiscussionAsync(nint window, DiscussionQuery query, CancellationToken token)
    {
        var bytes = await ReadAccountAsync(window, query.Url, 4 * 1024 * 1024, token);
        return await Task.Run(() => query.Parse(bytes), token);
    }
}

internal sealed partial class Shell
{
    const string DiscussionLabel = "评论区";
    Button? discussionButton;
    DiscussionPanel? discussion;

    // Opening is the sole entry point. A closed page owns no rows, no timer
    // and no pending work, including during a player or layout change.
    void ToggleDiscussion(Item item)
    {
        if (discussion != null) { CloseDiscussion(); return; }
        if (item.Kind != MediaKind.Video || item.Aid <= 0 || playingFromCache || playerWork == null ||
            FullView || miniMode || watch == null || discussionButton == null) return;
        var panel = discussion = new DiscussionPanel(this, playerWork.Token);
        watch.Add(panel.Panel, 1, 1, 1, 3);
        discussionButton.Background = Mark;
        discussionButton.Content = Label("Discussion", "收起" + DiscussionLabel, Accent, 14, true);
        Help(discussionButton, "收起评论区");
        ResizePlayer();
        panel.Load(new DiscussionQuery(item.Aid));
    }

    void CloseDiscussion(bool resize = true)
    {
        var panel = discussion;
        if (panel == null) return;
        discussion = null;
        panel.Dispose();
        if (discussionButton != null && resize)
        {
            discussionButton.Background = Soft;
            discussionButton.Content = Label("Discussion", DiscussionLabel, Body, 14, true);
            Help(discussionButton, "展开评论区");
        }
        if (resize && !closing) ResizePlayer();
    }

    sealed class DiscussionPanel : IDisposable
    {
        readonly Shell owner;
        readonly CancellationTokenSource lifetime;
        readonly Grid layout = Matrix("*", "a a * a");
        readonly TextBlock title = Text("评论", 17, Body, true);
        readonly Button hot, latest, write, back;
        readonly Border body = new();
        readonly StackPanel footer = Stack(6, true);
        readonly CancellationToken token;
        CancellationTokenSource? request;
        DiscussionQuery? current;
        DiscussionQuery? parent;
        BrowserContext? browser;
        long uid;
        bool submitting, locked;
        internal readonly Border Panel;
        internal DiscussionPanel(Shell shell, CancellationToken playback)
        {
            owner = shell;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(playback);
            token = lifetime.Token;
            Panel = new Border { Padding = new Thickness(18, 0, 0, 10), Child = layout };
            layout.RowSpacing = 8;
            var close = Btn("X", null, () => shell.CloseDiscussion(), Subtle, tip:"关闭评论区");
            layout.Add(Split(title, close));
            hot = Btn(null, "最热", () => Sort(false), size:13);
            latest = Btn(null, "最新", () => Sort(true), size:13);
            write = Btn(null, "写评论", () => Post(null), Accent, Mark, size:13);
            back = Btn("ArrowLeft", "返回评论", () => { if (parent != null) Load(parent); }, Subtle, size:13);
            layout.Add(Split(Stack(1, true, hot, latest, back), write, 2), 0, 1);
            layout.Add(body, 0, 2);
            footer.HorizontalAlignment = Horizontal.Center;
            layout.Add(footer, 0, 3);
        }

        void Sort(bool newest)
        {
            if (current is { Root:0 } query && query.Latest != newest)
                Load(query with { Latest = newest, Page = 1 });
        }

        internal void Load(DiscussionQuery query)
        {
            if (token.IsCancellationRequested || submitting) return;
            request?.Cancel();
            request?.Dispose();
            var cancel = request = CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct = cancel.Token;
            current = query;
            if (query.Root == 0) parent = query;
            bool thread = query.Root != 0;
            title.Text = thread ? "回复" : "评论";
            hot.Visible(!thread);
            latest.Visible(!thread);
            back.Visible(thread);
            hot.Background = query.Latest ? Clear : Soft;
            latest.Background = query.Latest ? Soft : Clear;
            write.IsEnabled = false;
            write.Content = Text(thread ? "写回复" : "写评论", 13, Accent, true);
            AutomationProperties.SetName(write, thread ? "写回复" : "写评论");
            footer.Children.Clear();
            body.Child = Text("正在加载…", 13, Subtle);
            owner.Safe(async () =>
            {
                try
                {
                    var context = await owner.ResolvePlaybackContextAsync(ct);
                    long viewer = owner.viewer?.Id ?? 0;
                    ct.ThrowIfCancellationRequested();
#if BILI_QA
                    owner.discussionReads++;
                    if (owner.delayDiscussion) await Task.Delay(5000, ct);
#endif
                    var data = context.Guest
                        ? await owner.catalog.DiscussionAsync(query, ct)
                        : await context.DiscussionAsync(owner.Handle, query, ct);
                    if (ct.IsCancellationRequested || request != cancel) return;
                    browser = context;
                    uid = viewer;
                    Show(query, data);
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested || request != cancel) return;
                    string reason = ex is CatalogError ? ex.Message : "暂时无法加载评论。";
                    body.Child = Stack(10, false, Text(reason, 14, Subtle, false, 0),
                        Plain("RefreshCw", "重试", () => Load(query)));
                }
            });
        }

        void Show(DiscussionQuery query, DiscussionPage data)
        {
            if (data.Total > 0) title.Text += "  " + Display.Number(data.Total);
            locked = data.Locked;
            write.IsEnabled = !locked;
            var rows = Stack(12);
            rows.Margin = new Thickness(0, 4, 12, 12);
            if (data.Entries.Length == 0)
                rows.Children.Add(Text(query.Latest ? "暂时没有可显示的最新评论" : "暂无可显示的评论", 13, Subtle, false, 0));
            foreach (var item in data.Entries)
            {
                var parts = Stack(6);
                var badges = Stack(5, true);
                if (item.Pinned) badges.Children.Add(Text("置顶", 12, Accent, true));
                if (item.Owner) badges.Children.Add(Text("UP 主", 12, Accent, true));
                if (item.Level > 0) badges.Children.Add(Text($"LV{item.Level}", 11, Quiet, true));
                parts.Children.Add(Split(Text(item.Name, 13, item.Owner ? Accent : Subtle, true), badges, 5));
                var message = Text(item.Message, 14, Body, false, 0);
                message.IsTextSelectionEnabled = true;
                parts.Children.Add(message);
                var like = Btn(null, null, tip:"评论点赞");
                like.Height = 28;
                like.Padding = Inset(5,0);
                bool liked = item.Liked;
                int count = item.Likes;
                void DrawLike()
                {
                    like.Content = Label("Like", Display.Number(count), liked ? Accent : Subtle, 12, false, 15, liked);
                    Help(like, liked ? "取消评论点赞" : "点赞评论");
                }
                DrawLike();
                like.Click += (_, _) =>
                {
                    if (current != query) return;
                    Submit(VideoPost.LikeReply(query.Aid, item.Id, !liked), () =>
                    {
                        liked = !liked;
                        count = Math.Max(0, count + (liked ? 1 : -1));
                        DrawLike();
                    });
                };
                var tools = Stack(4, true, like);
                if (!data.Locked)
                {
                    var respond = Btn(null, "回复", () => Post(item), Subtle, size:12, strong:false);
                    respond.Height = 28;
                    respond.Padding = Inset(4,0);
                    tools.Children.Add(respond);
                }
                parts.Children.Add(Split(Text(item.Created > 0 ? Display.Age(item.Created) : "", 12, Quiet), tools, 2));
                if (query.Root == 0 && item.Replies > 0)
                {
                    var thread = Btn("ChevronRight", $"查看 {item.Replies} 条回复",
                        () => Load(query with { Root = item.Id, Page = 1 }), Accent, Soft, size:12, icon:14);
                    thread.Height = 30;
                    parts.Children.Add(thread);
                }
                rows.Children.Add(parts);
                rows.Children.Add(Rule());
            }
            // Replace, rather than accumulate, pages. No scroll-triggered fetches.
            body.Child = Scroll(rows);
            if (query.Page > 1 || data.More)
            {
                var previous = Plain("ChevronLeft", "上一页", () => Load(query with { Page = query.Page - 1 }));
                previous.IsEnabled = query.Page > 1;
                var next = Plain("ChevronRight", "下一页", () => Load(query with { Page = query.Page + 1 }));
                next.IsEnabled = data.More;
                footer.Children.Add(previous);
                footer.Children.Add(Text(query.Page.ToString(), 12, Subtle));
                footer.Children.Add(next);
            }
        }

        bool Ready()
        {
            if (token.IsCancellationRequested || submitting || owner.modal) return false;
            if (browser?.Profile == null || uid <= 0 || !owner.HasProfile ||
                owner.account!.Profile != browser.Profile || owner.viewer?.Id != uid)
            {
                if (!owner.HasProfile || owner.viewer == null) owner.AccountClick(owner.accountButton);
                else if (current != null) { owner.Toast("正在刷新账号评论，请稍后重新操作"); Load(current); }
                return false;
            }
            return true;
        }

        void Post(VideoReply? target)
        {
            if (!Ready() || current is not { } query) return;
            owner.Safe(async () =>
            {
                long root = query.Root > 0 ? query.Root : target?.Id ?? 0;
                var input = new TextBox { PlaceholderText = "写下你的想法", MaxLength = 1000, AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap, MinWidth = 300, MinHeight = 100, MaxHeight = 220 };
                var label = target != null ? "回复 " + target.Name : root != 0 ? "回复评论" : "发表评论";
                if (await owner.Dialog(label, input, "发送") != ContentDialogResult.Primary ||
                    token.IsCancellationRequested || current != query || input.Text.Trim() is not { Length: > 0 } message) return;
                Submit(VideoPost.Reply(query.Aid, root, target?.Id ?? root, message),
                    () => owner.Toast("已提交，显示时间以 B 站审核为准"));
            });
        }

        void Submit(VideoPost action, Action success)
        {
            if (!Ready()) return;
            submitting = true;
            body.IsHitTestVisible = write.IsEnabled = false;
            owner.Safe(async () =>
            {
                try
                {
                    await browser!.SubmitAsync(owner.Handle, uid, action, token);
                    if (!token.IsCancellationRequested) success();
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                        owner.Toast(ex is CatalogError ? ex.Message : "未确认操作结果，请刷新后核对");
                }
                finally
                {
                    submitting = false;
                    if (!token.IsCancellationRequested)
                    {
                        body.IsHitTestVisible = true;
                        write.IsEnabled = !locked;
                    }
                }
            });
        }

        public void Dispose()
        {
            lifetime.Cancel();
            request?.Dispose();
            lifetime.Dispose();
            owner.watch?.Children.Remove(Panel);
            body.Child = null;
        }
    }
}
