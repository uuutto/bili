namespace Bili.Desktop;

internal sealed partial class Shell
{
    readonly record struct WatchActions(bool Live, bool Account, int Part, int Parts, bool Cover, bool Offline, bool Download, bool Description, bool Native);

    sealed class WatchDetails(TextBlock title)
    {
        public readonly TextBlock Title = title;
        public TextBlock? Byline;
        public StackPanel? Actions;
        public Button? Follow;
        public Button[]? Reactions;
        public double ActionWidth;
        public WatchActions? Layout;
        public (string Part, bool Offline)? RelatedFor;
        public Item[]? Related;
    }
    WatchDetails? watchDetails;
    sealed record LaterSource(string? Profile, string Query, Item[] Items, Dictionary<string, int> Positions, string? Group = null);
    LaterSource? laterSource;

    LaterSource LaterList(string? profile, string query, IEnumerable<Item> items, IEnumerable<LibraryEntry> entries)
    {
        var visible = CurrentRules.Inspect(items.ToList(), true).Where(r => !r.Verdict.Hidden).Select(r => r.Video).ToArray();
        var positions = entries.DistinctBy(e => e.Media.Key).ToDictionary(e => e.Media.Key, e => e.Seconds);
        return new(profile, query, visible, positions);
    }
    void ChangeLaterSource(LaterSource? source)
    {
        laterSource = source;
        if (!closing) UpdateQueueEntry();
        if (closing || miniMode || now == null || watchDetails == null) return;
        watchDetails.RelatedFor = null;
        UpdateWatchDetails(now);
        ResizePlayer();
    }

    // Resolve aliases and room IDs at click time. An event queued by a
    // departing page must never operate on the next video.
    Action ForWatchItem(Action<Item> action)
    {
        int seq = generation;
        return () =>
        {
            if (!closing && !miniMode && seq == generation && now is { } item)
                action(item);
        };
    }

    void UpdateWatchDetails(Item item, bool deferActions = false)
    {
        if (watchDetails is not { } info || watch == null || miniMode)
            return;
        info.Title.Text = item.Title;
        if (discussionButton != null)
        {
            discussionButton.Visible(!playingFromCache);
            discussionButton.IsEnabled = item.Aid > 0 && playerWork != null;
        }
        // A cached BV may have started as an online card. Drop its website
        // button even if we are currently in a title-only layout.
        if (playingFromCache && siteAction is { } site)
        {
            if (site.Parent is Panel parent)
                parent.Children.Remove(site);
            toolbarLabels.RemoveAll(entry => entry.Button == site);
            siteAction = null;
        }
        if (info.Byline == null || info.Actions == null)
            return; // Focus and minimal layouts have only the title.
        ToolTipService.SetToolTip(info.Title, item.Title);
        bool live = item.IsLive;
        UpdateByline(item, info.Byline);
        if (!deferActions) UpdateWatchActions(item, info, info.Actions);

        // A richer title or description doesn't change the related list.
        // If an alias resolved, check the exclusion before replacing cards.
        bool offline = playingFromCache || item.Kind == MediaKind.File || cache.Find(item) != null;
        if (info.RelatedFor == (item.PartKey, offline))
            return;
        if (laterSource is { } source && !live)
        {
            if (nextBox != null) watch.Children.Remove(nextBox);
            info.RelatedFor = (item.PartKey, offline);
            info.Related = null;
            RenderRelated(source.Items.Where(i => i.Key != item.Key).ToArray(), false, false, source);
            return;
        }
        var rules = CurrentRules;
        var items = offline
            ? cache.Snapshot.Where(j => j.Complete && j.Media.PartKey != item.PartKey && File.Exists(cache.PathOf(j))).Select(j => j.Media).Take(4).ToArray()
            : pages[live ? PageId.Live : PageId.Home].Items.DistinctBy(i => i.Key)
                .Where(i => i.Key != item.Key && !rules.Evaluate(i).Hidden).Take(4).ToArray();
        bool unchanged = info.RelatedFor?.Offline == offline && info.Related != null && info.Related.SequenceEqual(items);
        info.RelatedFor = (item.PartKey, offline);
        if (unchanged)
            return;
        info.Related = items;
        if (nextBox != null)
        {
            watch.Children.Remove(nextBox);
            nextBox = null;
        }
        if (!offline || items.Length > 0)
            RenderRelated(items, live, offline);
    }

    void UpdateByline(Item item, TextBlock line)
    {
        bool live = item.IsLive;
        var byline = item.Author;
        if (live)
            byline += (byline == "" ? "" : "   ·   ") + "房间 " + item.Id;
        if (!live && item.Created > 0)
            byline += "   ·   " + Display.Age(item.Created);
        if (item.Views > 0)
            byline += "   ·   " + Display.Number(item.Views) + (live ? " 热度" : " 播放");
        if (playingFromCache)
            byline += "   ·   离线播放";
        if (nativeStream != null)
        {
            byline += nativeStream.Dash == null ? "   ·   原生点播" : "   ·   原生点播 · DASH";
            if (media?.PlaybackSession is { NaturalVideoWidth: > 0 } session)
                byline += $" {session.NaturalVideoWidth}×{session.NaturalVideoHeight}";
        }
        line.Text = byline;
        line.Visible(byline.Length != 0);
    }

    void UpdateWatchActions(Item item, WatchDetails info, StackPanel actions)
    {
        bool offerDownload = !playingFromCache && (item.Kind == MediaKind.Video ||
            item.SourceFile?.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) == true);
        int parts = item.Parts.Length > 1 ? item.Parts.Length : 0;
        var layout = new WatchActions(item.IsLive, HasProfile, item.Page, parts, item.Cover.Length > 0,
            playingFromCache, offerDownload, item.Description.Length > 0, nativeStream != null);
        if (info.Layout == layout)
        {
            RefreshReactions();
            if (layout.Live)
                RefreshFollowAction();
            else
                RefreshLaterAction();
            return;
        }
        info.Layout = layout;
        actions.Children.Clear();
        info.Reactions = null;
        if (layout.Live)
        {
            if (layout.Account)
                actions.Children.Add(Primary("Heart", "管理账号关注", ForWatchItem(ManageFollow)));
            info.Follow = Plain(layout.Account ? "Bookmark" : "Heart", "本机关注", ForWatchItem(current => Follow(current, null)));
            actions.Children.Add(info.Follow);
            RefreshFollowAction();
            actions.Children.Add(Plain("Copy", "复制链接", ForWatchItem(current =>
            {
                if (current.PublicUrl is not string url)
                    return;
                ToClipboard(url);
                Toast("已复制直播间链接");
            })));
        }
        else
        {
            if (item.Kind == MediaKind.Video && !layout.Offline)
                AddReactions(info, actions);
            if (layout.Parts > 1)
                actions.Children.Add(Plain("ListVideo", $"分 P  {layout.Part} / {layout.Parts}", ForWatchItem(current => Safe(() => ChoosePart(current)))));
            if (layout.Cover)
                actions.Children.Add(Plain("ImageDown", "保存封面", ForWatchItem(current => Safe(() => SaveCover(current)))));
            if (layout.Offline)
                actions.Children.Add(Plain("HardDrive", "离线缓存", () => Navigate(PageId.Cache)));
            else if (layout.Download)
                actions.Children.Add(Primary("Download", "缓存视频", ForWatchItem(current => Safe(() => AddDownload(current)))));
            laterAction ??= Plain("Clock3", "稍后再看", ForWatchItem(current => Safe(() => ChangeLaterAsync(current))));
            actions.Children.Add(laterAction);
            if (layout.Native)
                actions.Children.Add(Plain("CirclePlay", "切回官方播放", () => SwitchToOfficial()));
            RefreshLaterAction();
        }
        if (layout.Description)
            actions.Children.Add(Btn("Info", "简介", ForWatchItem(current => Safe(async () =>
            {
                await Dialog(current.IsLive ? "房间简介" : "视频简介", Text(current.Description, 14, Body, false, 0), null, "关闭");
            })), Subtle));
        FitWatchActions(info, info.ActionWidth);
    }

    // Keep the three social icons and the current part visible first. Other
    // actions drop their captions from right to left only as needed.
    void FitWatchActions(WatchDetails info, double width)
    {
        info.ActionWidth = width;
        if (info != watchDetails || width <= 0 || info.Reactions == null || info.Actions is not { } row)
            return;
        double remaining = width - (row.Children.Count - 1) * row.Spacing - row.Children.Count * 36;
        foreach (var button in row.Children.OfType<Button>())
        {
            if (button.Content is not StackPanel label || label.Children.Count != 2 ||
                label.Children[1] is not TextBlock caption)
                continue;
            caption.Visible(true);
            caption.Measure(new Windows.Foundation.Size(double.PositiveInfinity, 36));
            double extra = Math.Ceiling(caption.DesiredSize.Width) + 17;
            bool expand = remaining >= extra;
            caption.Visible(expand);
            label.Spacing = expand ? 8 : 0;
            button.Width = expand ? double.NaN : 36;
            button.Padding = Inset(expand ? 13 : 0, 0);
            if (expand) remaining -= extra;
            else ToolTipService.SetToolTip(button, AutomationProperties.GetName(button));
        }
    }

    void RefreshFollowAction()
    {
        if (watchDetails?.Follow is not { } button || now?.IsLive != true)
            return;
        string title = db.Contains(PageId.Live, now) ? "本机已关注" : "本机关注";
        if (AutomationProperties.GetName(button) == title)
            return;
        button.Content = Label(HasProfile ? "Bookmark" : "Heart", title, Body, 14, true);
        AutomationProperties.SetName(button, title);
    }
}
