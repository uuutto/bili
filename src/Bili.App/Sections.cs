namespace Bili.Desktop;

internal sealed partial class Shell
{
    void AddTab(StackPanel tabs, string label, bool active, Action action)
    {
        var b = Btn(null, label, action, active ? OnTab : Subtle, active ? Tab : Clear, label, 14, strong: active);
        b.Height = 34;
        b.Padding = Inset(11, 0);
        if (active)
            b.Loaded += (_, _) => b.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        tabs.Children.Add(b);
    }

    bool SectionTabs(StackPanel tabs)
    {
        void Site(string label, Action click) =>
            tabs.Children.Add(Btn("ExternalLink", label, click, Subtle, tip: label, size: 14, icon: 16));
        switch (route)
        {
            case PageId.Popular:
                AddTab(tabs, "综合热门", List.TopicIndex == 0, () => ChooseTopic(0, false));
                AddTab(tabs, "入站必刷", List.TopicIndex == 1, () => ChooseTopic(1, false));
                Site("每周必看", OpenSectionPage);
                return true;
            case PageId.Ranking:
                AddTab(tabs, "全站榜", true, () => RefreshPage());
                Site("分区榜", OpenSectionPage);
                return true;
            case PageId.Dynamics:
                if (HasProfile)
                {
                    AddTab(tabs, "全部", !List.Filtered, () => FilterPersonal(false));
                    AddTab(tabs, "视频", List.Filtered, () => FilterPersonal(true));
                    Site("站内动态", OpenAccountPage);
                }
                return true;
            case PageId.Live when List.Followed:
                AddTab(tabs, "全部", false, () => ChooseTopic(0, false));
                if (HasProfile)
                {
                    AddTab(tabs, "我的关注", AccountMode && !List.Filtered, () => ChooseTopic(0, true));
                    AddTab(tabs, "只看开播", AccountMode && List.Filtered, () => FilterPersonal(true));
                    AddTab(tabs, "本机关注", List.LocalOnly, () => ChooseTopic(0, true, true));
                    Site("站内管理", OpenAccountPage);
                }
                else
                {
                    AddTab(tabs, "本机关注", true, () => LocalPage());
                    AddTab(tabs, "登录同步", false, () => AccountClick(accountButton));
                }
                return true;
            default:
                return false;
        }
    }

    void FilterPersonal(bool filtered)
    {
        if (!HasProfile || !LibraryRoute || (List.Filtered == filtered && !List.LocalOnly && List.Query == ""))
            return;
        CancelBrowse();
        List.Filtered = filtered;
        List.LocalOnly = false;
        List.LibraryProfile = null;
        List.Query = search.Text = "";
        RenderTopics();
        LoadLibrary(false);
    }

    static void AddRank(Grid art, int rank)
    {
        var color = rank switch
        {
            1 => Paint("BC3B34", 248),
            2 => Paint("BF520F", 248),
            3 => Paint("976317", 248),
            _ => Paint("0B161E", 200)
        };
        var number = Text(rank.ToString(), 15, White, true);
        number.TextAlignment = TextAlignment.Center;
        var mark = PanelOf(number, color, 7, Inset(8, 4));
        mark.MinWidth = 32;
        mark.HorizontalAlignment = Horizontal.Left;
        mark.VerticalAlignment = Vertical.Top;
        mark.Margin = new Thickness(10);
        art.Add(mark);
    }

    static void AddPostBadge(Grid art, string label)
    {
        var badge = PanelOf(Text(label, 12, White, true), Paint("0B161E", 202), 6, Inset(9, 4));
        badge.HorizontalAlignment = Horizontal.Left;
        badge.VerticalAlignment = Vertical.Top;
        badge.Margin = new Thickness(10);
        art.Add(badge);
    }

    static Grid TextPost(Item item)
    {
        var card = Matrix();
        card.Background = Mark;
        card.CornerRadius = new CornerRadius(11);
        var quote = Text(item.Description == "" ? item.Title : item.Description, 16, Body, false, 4);
        quote.LineHeight = 24;
        quote.TextTrimming = TextTrimming.CharacterEllipsis;
        quote.Margin = new Thickness(19, 42, 19, 22);
        quote.VerticalAlignment = Vertical.Center;
        card.Add(quote);
        return card;
    }

    // Remember only membership confirmed by the current profile, in memory.
    readonly HashSet<string> confirmedRooms = [];
    Button FollowButton(Item item)
    {
        bool accountAction = HasProfile && !(route == PageId.Live && List.Followed && List.LocalOnly);
        bool saved = accountAction ? (AccountMode && route == PageId.Live || confirmedRooms.Contains(item.Id)) : db.Contains(PageId.Live, item);
        var b = Btn("Heart", null, tip: accountAction ? saved ? "账号已关注 · 管理关注" : "在 B 站账号中管理关注" : saved ? "取消本机关注" : "加入本机关注");
        b.Content = Icon("Heart", saved ? Accent : Subtle, 17, saved);
        b.Click += (_, _) =>
        {
            if (accountAction)
                ManageFollow(item);
            else
                Follow(item, b);
        };
        return b;
    }
}
