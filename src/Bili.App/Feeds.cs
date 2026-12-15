using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage.Streams;
using Windows.Foundation;
using Microsoft.UI.Xaml.Media.Animation;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    sealed class BrowseState
    {
        public string Query = "";
        public int TopicIndex;
        public bool Followed, Loaded, HasMore = true, Stale;
        public string Notice = "";
        public int Page;
        public double Scroll;
        public string CacheKey = "";
        public List<Item> Items = [];
        public List<Review> Hidden = [];
        public bool LocalOnly, Filtered;
        public List<LibraryEntry> Personal = [];
        public LibraryCursor? Cursor;
        public string? LibraryProfile;
        public long FreshUntil, ViewerId;
    }
    // Only one public first page per tab. User searches and personal pages
    // never enter the snapshot cache.
    readonly Dictionary<(PageId Page, int Topic), (long Until, BrowseResult Data)> recentTopics = new();
    CancellationTokenSource? browseRequest;
    int requestVersion;
    int searchAttempt;
    bool fetching;
    ScrollViewer? feedScroll;
    ItemsRepeater? cards;
    UniformGridLayout? layout;
    TextBlock? warning;
    FrameworkElement? warningBox;
    FrameworkElement? noItems;
    FrameworkElement? feedTitle;
    Button? advance;
    Grid? feedGrid;
    Border? filterRow;
    ProgressBar? loading;
    int columns;
    double cardWidth;
    readonly DataTemplate tileTemplate = (DataTemplate)XamlReader.Load("""<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Grid HorizontalAlignment="Stretch" VerticalAlignment="Stretch" /></DataTemplate>""");
    BrowseState List => pages[route];
    string RouteName => primaryNav.Concat(secondaryNav).First(x => x.Id == route).Title;
    void Navigate(PageId id)
    {
        if (closing || modal)
            return;
        if (OnWatch)
            EndPlayback(refreshList: false);
        RememberScroll();
        CancelBrowse();
        suspendedFeed = false;
        CloseSuggestions();
        cachePanel = null;
        pageHost.Child = null;
        feedScroll = null;
        cards = null;
        accountRows = null;
        feedReviews.Clear();
        parkedFeed = false;
        layout = null;
        feedGrid = null;
        HideContinue();
        continueHost = null;
        if (id != route && HasProfile && (id is PageId.Later or PageId.History || id == PageId.Live && pages[id].Followed))
            pages[id].LocalOnly = false;
        route = id;
        if (PublicVideos)
            ruleSource = route;
        search.Text = Browsing ? List.Query : "";
        RefreshNav();
        UpdateTop();
        if (id == PageId.Cache)
        {
            RenderCache();
            return;
        }
        if (id == PageId.Settings)
        {
            RenderSettings();
            return;
        }
        if (id == PageId.Rules)
        {
            SelectFilterTab(0);
            RenderRules();
            return;
        }
        OpenFeed();
    }
    void RememberScroll()
    {
        if (!suspendedFeed && !parkedFeed && Browsing && feedScroll != null)
            List.Scroll = feedScroll.VerticalOffset;
    }
    void CancelBrowse()
    {
        automaticRefresh = false;
        requestVersion++;
        browseRequest?.Cancel();
        browseRequest?.Dispose();
        browseRequest = null;
        fetching = false;
        loading?.Visible(false);
        if (noItems is Grid host && host.Children.FirstOrDefault() is Grid { Tag: "skeleton" }) host.Children.Clear();
        if (advance != null)
            advance.IsEnabled = true;
        if (feedGrid?.Tag is Button more)
            more.IsEnabled = true;
    }
    void OpenFeed()
    {
        var state = List;
        feedGrid = Matrix("*", "a a a a *");
        feedTitle = TitleText(RouteName);
        filterRow = new Border();
        var heading = Matrix("a * a", "a");
        heading.ColumnSpacing = 17;
        heading.Add(feedTitle);
        heading.Add(filterRow, 1);
        advance = Btn("RefreshCw", "换一批", () => RefreshPage(), Subtle, null, "刷新当前列表", 14, 16);
        heading.Add(advance, 2);
        feedGrid.Add(heading);
        loading = new ProgressBar { IsIndeterminate = true, Height = 3, Foreground = Accent, Background = Clear, Margin = new Thickness(0, 4, 0, 0) };
        loading.Visible(false);
        feedGrid.Add(loading, 0, 1);
        warning = Text("", 13, Subtle, false, 3);
        var notice = Split(warning, Btn("ExternalLink", "前往 B 站", OpenWebSearch, Accent, null, "在默认浏览器打开 B 站"));
        warningBox = PanelOf(notice, Soft, 9, new Thickness(14, 2, 6, 2));
        warningBox.Margin = new Thickness(0, 10, 0, 0);
        warningBox.Visible(false);
        feedGrid.Add(warningBox, 0, 2);
        layout = new UniformGridLayout
        {
            MinItemWidth = 250,
            MinItemHeight = 238,
            MinColumnSpacing = 18,
            MinRowSpacing = 21,
            ItemsJustification = UniformGridLayoutItemsJustification.Start,
            ItemsStretch = UniformGridLayoutItemsStretch.Fill,
            MaximumRowsOrColumns = 3,
            Orientation = Orientation.Horizontal
        };
        cards = new ItemsRepeater { Layout = layout, ItemTemplate = tileTemplate, VerticalAlignment = Vertical.Top, VerticalCacheLength = CoverBudget };
        cards.ElementPrepared += TileReady;
        cards.ElementClearing += (_, e) => { if (e.Element is Grid g) g.Children.Clear(); };
        var holder = Matrix("*", "a a");
        holder.Add(cards);
        var more = Btn("ChevronDown", "加载更多", () => LoadPage(true, false), Accent, Soft);
        more.HorizontalAlignment = Horizontal.Center;
        more.Margin = new Thickness(0, 14, 0, 26);
        holder.Add(more, 0, 1);
        var stack = Matrix();
        feedScroll = Scroll(holder);
        feedScroll.ViewChanged += (sender, e) =>
        {
            if (!ReferenceEquals(sender, feedScroll) || !Browsing || suspendedFeed || parkedFeed) return;
            if (e.IsIntermediate)
                scrollingUntil = Environment.TickCount64 + 95;
            else
            {
                scrollingUntil = 0;
                List.Scroll = feedScroll.VerticalOffset;
            }
        };
        stack.Add(feedScroll);
        noItems = Matrix();
        stack.Add(noItems);
        if (route == PageId.Home)
            continueHost = feedGrid.Add(new Border(), 0, 3);
        feedGrid.Add(stack, 0, 4);
        stack.Margin = new Thickness(0, 18, 0, 0);
        feedGrid.Tag = more;
        pageHost.Child = feedGrid;
        ResizeFeed();
        RenderTopics();
        if (AccountMode)
        {
            if (CanReuseLibrary(state)) FilterAccountItems();
            else LoadLibrary(false);
        }
        else if (LibraryRoute || state.Followed)
            LocalPage();
        else if (!state.Loaded)
        {
            LoadPage(false, false);
        }
        else
            ApplyFeed(true);
    }
    void ResizeFeed()
    {
        if (feedGrid == null || layout == null)
            return;
        double gap = AvailableWidth < 680 ? 16 : 28;
        feedGrid.Margin = new Thickness(gap, 14, gap, 0);
        double available = Math.Max(250, AvailableWidth - 2 * gap);
        int n = available switch
        {
            >= 1550 => 5,
            >= 1180 => 4,
            >= 776 => 3,
            >= 498 => 2,
            _ => 1
        };
        double spacing = prefs.CardSpace switch { 0 => 10, 2 => 26, _ => 18 };
        if (prefs.CardColumns is >= 2 and <= 6)
            n = Math.Min(prefs.CardColumns, Math.Max(1, (int)((available + spacing) / (210 + spacing))));
        layout.MinColumnSpacing = spacing;
        layout.MinRowSpacing = spacing + 3;
        double w = Math.Floor((available - spacing * (n - 1)) / n);
        if (Math.Abs(cardWidth - w) < .6 && columns == n && layout.MaximumRowsOrColumns == n && Math.Abs(layout.MinItemWidth - (w - 14)) < 2)
            return;
        cardWidth = w;
        columns = n;
        layout.MaximumRowsOrColumns = n;
        layout.MinItemWidth = Math.Max(142, w - 14);
        layout.MinItemHeight = Math.Ceiling(w * 9 / 16d) + 78;
        if (advance != null && Browsing)
            UpdateAdvance();
    }
    void UpdateAdvance()
    {
        if (advance == null)
            return;
        bool history = route == PageId.History && !AccountMode;
        advance.Visible(AccountMode || PublicVideos || route is PageId.Live or PageId.History);
        string title = history ? "清空历史" : route == PageId.Home && List.TopicIndex == 0 && List.Query == "" ? "换一批" : "刷新";
        advance.Content = Label(history ? "Trash2" : "RefreshCw", AvailableWidth > 640 ? title : null, Subtle, 14, true, 16);
        Help(advance, title);
    }
    void RenderTopics()
    {
        RefreshContinue();
        if (filterRow == null)
            return;
        var tabs = Stack(4, true);
        tabs.VerticalAlignment = Vertical.Center;
        var nav = new ScrollViewer
        {
            Content = tabs,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsHorizontalRailEnabled = true,
            IsTabStop = false,
            VerticalAlignment = Vertical.Center
        };
        filterRow.Child = nav;
        var state = List;
        bool live = route == PageId.Live;
        if (feedTitle is TextBlock head)
            head.Text = state.Query != "" ? "搜索" : RouteName;
        UpdateAdvance();
        if (route is PageId.Later or PageId.History)
            LibraryTabs(tabs);
        if (SectionTabs(tabs) && state.Query == "")
            return;
        if (state.Query != "")
        {
            string term = state.Query.Length > 20 ? state.Query[..(char.IsHighSurrogate(state.Query[19]) ? 19 : 20)] + "…" : state.Query;
            tabs.Children.Add(Btn("X", term, () => { search.Text = ""; RunSearch(); }, Accent, Mark, "清除搜索条件"));
            return;
        }
        if (route is PageId.Later or PageId.History)
            return;
        var topics = live ? Catalog.LiveTopics : Catalog.VideoTopics;
        void Chip(int i, string title, bool followed = false)
        {
            var active = followed ? state.Followed : !state.Followed && i == state.TopicIndex;
            var c = Btn(null, title, () => ChooseTopic(i, followed), active ? OnTab : Subtle, active ? Tab : Clear, size: 14, strong: active);
            c.Height = 34;
            c.Padding = Inset(11, 0);
            if (active)
                c.Loaded += (_, _) => c.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            tabs.Children.Add(c);
        }
        for (int i = 0; i < topics.Length; i++)
        {
            Chip(i, topics[i].Label);
            if (live && i == 0)
            {
                Chip(0, "我的关注", true);
                if (HasProfile)
                    AddTab(tabs, "本机关注", false, () => ChooseTopic(0, true, true));
            }
        }
    }
    void ChooseTopic(int index, bool followed, bool local = false)
    {
        var s = List;
        if (s.TopicIndex == index && s.Followed == followed && s.Query.Length == 0 && s.LocalOnly == local && !s.Filtered)
            return;
        CancelBrowse();
        s.Query = search.Text = "";
        s.TopicIndex = index;
        s.Followed = followed;
        s.LocalOnly = local;
        s.Filtered = false;
        s.Personal = [];
        s.LibraryProfile = null;
        s.Cursor = null;
        s.Scroll = 0;
        s.Page = 0;
        s.HasMore = true;
        s.Loaded = false;
        s.Notice = "";
        s.Items = [];
        s.Stale = false;
        RenderTopics();
        if (followed)
        {
            LocalPage();
            return;
        }
        if (recentTopics.TryGetValue((route, index), out var previous) && previous.Until > Environment.TickCount64)
        {
            s.Items = previous.Data.Items;
            s.HasMore = previous.Data.More;
            s.Loaded = true;
            s.Page = 1;
            ApplyFeed(false);
            return;
        }
        LoadPage(false, false, debounce: true);
    }
    void LocalPage()
    {
        if (AccountMode)
        {
            LoadLibrary(false);
            return;
        }
        var s = List;
        s.LibraryProfile = null;
        s.Personal = [];
        s.Cursor = null;
        var source = route == PageId.Dynamics ? [] : db.Library(route);
        s.Items = s.Query == "" ? source : LocalStore.Match(source, s.Query).ToList();
        s.Notice = s.Followed ? HasProfile ? "本机关注仅在这台电脑上保存。" : "当前显示本机关注，登录后可查看 B 站账号关注的主播。" : "";
        s.Loaded = true;
        s.HasMore = false;
        s.Stale = false;
        ApplyFeed(true);
    }
    void RunSearch()
    {
        CloseSuggestions();
        int attempt = ++searchAttempt;
        string word = Address.ExtractInput(search.Text);
        if (word.Length > 2048)
        {
            Toast("输入内容过长。");
            return;
        }
        if (Address.TryParse(word, route == PageId.Live, out var target))
        {
            search.Text = Browsing ? List.Query : "";
            OpenTarget(target);
            return;
        }
        if (Uri.TryCreate(word, UriKind.Absolute, out var url))
        {
            if (url.IdnHost == "b23.tv" && Address.IsBili(url))
            {
                int stamp = requestVersion, seq = generation;
                search.Text = Browsing ? List.Query : "";
                Safe(async () =>
                {
                    var link = await catalog.ResolveShortLinkAsync(word, lifetime.Token);
                    if (closing || generation != seq || stamp != requestVersion || attempt != searchAttempt)
                        return;
                    if (link != null)
                        OpenTarget(link);
                    else
                        Toast("短链接未指向可识别的视频或直播。");
                });
                return;
            }
            Toast("请粘贴 B 站视频、直播链接或 BV 号。");
            return;
        }
        if (word.Length > 80)
        {
            Toast("关键词最长为 80 个字。");
            return;
        }
        if (route == PageId.Live && List.Followed && !AccountMode && !OnWatch)
        {
            List.Query = word;
            List.Scroll = 0;
            RenderTopics();
            LocalPage();
            return;
        }
        if (AccountMode && !OnWatch)
        {
            List.Query = word;
            List.Scroll = 0;
            RenderTopics();
            FilterAccountItems();
            return;
        }
        RememberTerm(word);
        var dest = route == PageId.Live ? PageId.Live : PageId.Home;
        if (route is PageId.Later or PageId.History)
            dest = route;
        var s = pages[dest];
        s.Query = word;
        s.TopicIndex = 0;
        s.Followed = s.LocalOnly = s.Filtered = false;
        s.LibraryProfile = null;
        s.Personal = [];
        s.Cursor = null;
        s.Scroll = 0;
        s.Loaded = false;
        s.Page = 0;
        s.HasMore = true;
        s.Items = [];
        s.Notice = "";
        s.Stale = false;
        if (!Browsing || dest != route || OnWatch)
        {
            Navigate(dest);
            return;
        }
        CancelBrowse();
        RenderTopics();
        if (dest is PageId.Later or PageId.History)
            LocalPage();
        else
        {
            ApplyFeed(false);
            LoadPage(false, false);
        }
    }
    void OpenWebSearch()
    {
        if (route is PageId.Ranking or PageId.Popular)
        {
            OpenSectionPage();
            return;
        }
        if (AccountMode)
        {
            OpenAccountPage();
            return;
        }
        string word = List.Query;
        if (word.Length == 0)
            OpenUrl(route == PageId.Live ? "https://live.bilibili.com/" : Catalog.VideoTopics[List.TopicIndex].PageUrl() ?? "https://www.bilibili.com/");
        else
            OpenUrl("https://search.bilibili.com/" + (route == PageId.Live ? "live" : "all") + "?keyword=" + Uri.EscapeDataString(word));
    }
    void RefreshPage()
    {
        if (AccountMode)
            LoadLibrary(false);
        else if (route == PageId.Dynamics)
            AccountClick(accountButton);
        else if (route == PageId.History)
        {
            Safe(async () =>
            {
                if (await Ask("清空本机播放历史？", "这会移除本机播放位置，B 站账号记录、稍后再看和缓存不受影响。", "清空本机历史"))
                {
                    db.Clear(PageId.History);
                    LocalPage();
                }
            });
        }
        else if (List.Followed)
            LocalPage();
        else
            LoadPage(false, route == PageId.Home && List.TopicIndex == 0 && List.Query == "" && List.HasMore);
    }

    void LoadPage(bool append, bool next, bool debounce = false, bool automatic = false)
    {
        if (fetching || !Browsing)
            return;
        if (AccountMode)
        {
            LoadLibrary(append);
            return;
        }
        CancelBrowse();
        browseRequest = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var stamp = requestVersion;
        var token = browseRequest.Token;
        var s = List;
        int page = append || next ? s.Page + 1 : 1;
        var pageId = route;
        bool live = pageId == PageId.Live;
        var topic = (live ? Catalog.LiveTopics : Catalog.VideoTopics)[s.TopicIndex];
        string query = s.Query;
        string key = pageId switch
        {
            PageId.Popular => "popular",
            PageId.Ranking => "ranking",
            PageId.Live => "live",
            _ => "home"
        };
        if (s.TopicIndex > 0)
            key += "-" + s.TopicIndex;
        s.CacheKey = key;
        automaticRefresh = automatic;
        fetching = true;
        if (!append && !next && !automatic && !s.Loaded && s.Items.Count == 0)
        {
            if (query.Length == 0 && !s.Followed && (PublicVideos || live))
            {
                s.Items = db.ReadBrowse(key);
                if (s.Items.Count > 0)
                {
                    var refreshed = DateTimeOffset.FromUnixTimeSeconds(db.BrowseStamp(key)).ToLocalTime();
                    s.Stale = true;
                    s.Notice = $"{refreshed:MM-dd HH:mm} 的列表，正在刷新" + (live ? "，开播状态待核实。" : "。");
                }
            }
            ApplyFeed(false);
        }
        loading?.Visible(!automatic);
        if (noItems is Grid placeholder && s.Items.Count == 0 && !append)
        {
            placeholder.Children.Clear();
            LoadingCards(placeholder);
            placeholder.Visible(true);
        }
        else noItems?.Visible(false);
        advance!.IsEnabled = false;
        if (feedGrid?.Tag is Button more)
            more.IsEnabled = false;
        Safe(async () =>
        {
            try
            {
                if (debounce)
                    await Task.Delay(250, token);
                var result = pageId switch
                {
                    PageId.Popular => await catalog.PopularAsync(s.TopicIndex, page, token),
                    PageId.Ranking => await BrowserContext.RankingAsync(Handle, Path.Combine(db.Root, "Player"), token),
                    PageId.Live => await catalog.RoomsAsync(topic, query, page, token),
                    _ => await catalog.VideosAsync(topic, query, page, token)
                };
                if (token.IsCancellationRequested || stamp != requestVersion)
                    return;
                if (automatic && (!IsPublicFrontPage || result.Items.Count == 0))
                {
                    CancelBrowse();
                    return;
                }
                if (append || s.Stale && !next && s.Items.Count > 0)
                    RememberScroll();
                else
                    s.Scroll = 0;
                if (!append)
                    s.Items = [];
                s.Items = s.Items.Concat(result.Items).DistinctBy(x => x.Key).Take(1000).ToList();
                s.Page = page;
                s.Loaded = true;
                s.Stale = false;
                s.HasMore = result.More && s.Items.Count < 1000;
                s.Notice = "";
                if (s.Query == "" && page == 1 && s.Items.Count != 0)
                {
                    recentTopics[(pageId, s.TopicIndex)] = (Environment.TickCount64 + (live ? 60_000 : 180_000), result);
                    db.SaveBrowse(key, s.Items);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (CatalogError ex)
            {
                if (token.IsCancellationRequested || stamp != requestVersion)
                    return;
                s.Stale = true;
                s.Notice = ex.Message;
                if (query != "")
                {
                    if (s.Items.Count == 0)
                    {
                        var matched = await Task.Run(() => db.SearchKnown(live ? MediaKind.Live : MediaKind.Video, query), token);
                        if (token.IsCancellationRequested || stamp != requestVersion)
                            return;
                        s.Items = matched;
                        s.Notice += s.Items.Count > 0 ? " 仅显示本机匹配结果。" : " 本机暂无匹配，可前往 B 站搜索。";
                    }
                    else
                        s.Notice += " 仅显示已加载的结果。";
                }
                else
                {
                    if (s.Items.Count == 0)
                        s.Items = db.ReadBrowse(key);
                    if (s.Items.Count > 0)
                        s.Notice += live ? " 正在显示上次列表，开播状态待核实。" : " 当前显示上次载入的内容。";
                }
                s.HasMore = false;
                s.Loaded = s.Items.Count > 0;
            }
            finally
            {
                if (stamp == requestVersion && !closing)
                {
                    automaticRefresh = false;
                    fetching = false;
                    loading?.Visible(false);
                    advance!.IsEnabled = true;
                    if (feedGrid?.Tag is Button button)
                        button.IsEnabled = true;
                    ApplyFeed(true);
                }
            }
        });
    }

    readonly Dictionary<string, Review> feedReviews = new();
    Preferences? filterPreferences;
    RuleSet? compiledRules;
    RuleSet CurrentRules
    {
        get
        {
            // Settings are immutable snapshots. Volume, palette and window changes leave
            // the filter arrays untouched, so they need not invalidate visible cards.
            if (compiledRules == null || filterPreferences is not { } p ||
                p.Filtering != prefs.Filtering || p.Words != prefs.Words || p.DescriptionWords != prefs.DescriptionWords ||
                p.HiddenVideos != prefs.HiddenVideos || p.Exceptions != prefs.Exceptions ||
                p.BlockedAuthors != prefs.BlockedAuthors || p.TrustedAuthors != prefs.TrustedAuthors)
            {
                feedReviews.Clear();
                filterPreferences = prefs;
                compiledRules = new RuleSet(prefs);
            }
            return compiledRules;
        }
    }
    bool PublicFeed => Browsing && !AccountMode && !List.Followed && (PublicVideos || route == PageId.Live);

    // Retain the source and unchanged Review objects so ItemsRepeater leaves
    // existing tiles, decoded covers and input focus alone when appending.
    List<Review> ReviewFeed(BrowseState state)
    {
        var rules = CurrentRules;
        if (!PublicFeed) feedReviews.Clear();
        if (!PublicFeed)
            return rules.Inspect(state.Items, !PublicVideos);
        var keys = new HashSet<string>();
        var results = new List<Review>(state.Items.Count);
        foreach (var item in state.Items)
        {
            if (!keys.Add(item.Key))
                continue;
            if (!feedReviews.TryGetValue(item.Key, out var review) || review.Video != item)
                feedReviews[item.Key] = review = new Review(item, rules.Evaluate(item, !PublicVideos));
            results.Add(review);
        }
        if (keys.Count < feedReviews.Count)
            foreach (var key in feedReviews.Keys.Where(k => !keys.Contains(k)).ToArray())
                feedReviews.Remove(key);
        return results;
    }
    void UpdateCards(List<Review> visible)
    {
        if (cards == null)
            return;
        if (!AccountMode && accountRows != null)
        {
            accountRows = null;
            cards.ItemsSource = null;
        }
        if (!PublicFeed && !AccountMode)
            cards.ItemsSource = visible;
        else if (cards.ItemsSource is ObservableCollection<Review> rows && (!AccountMode || accountRows == List.Personal))
        {
            while (rows.Count > visible.Count)
                rows.RemoveAt(rows.Count - 1);
            for (int i = 0; i < visible.Count; i++)
            {
                if (i == rows.Count)
                    rows.Add(visible[i]);
                else if (rows[i] != visible[i])
                    rows[i] = visible[i];
            }
        }
        else
        {
            cards.ItemsSource = new ObservableCollection<Review>(visible);
            accountRows = AccountMode ? List.Personal : null;
        }
    }
    void ApplyFeed(bool restore)
    {
        if (suspendedFeed || parkedFeed || cards == null || feedScroll == null || !Browsing)
            return;
        var s = List;
        var all = ReviewFeed(s);
        s.Hidden = all.Where(x => x.Verdict.Hidden).ToList();
        var visible = all.Where(x => !x.Verdict.Hidden).ToList();
        double offset = restore ? s.Scroll : 0;
        UpdateCards(visible);
        UpdateTop();
        if (feedGrid!.Tag is Button more)
            more.Visible(s.HasMore && s.Loaded && s.Items.Count > 0);
        warning!.Text = s.Notice;
        warningBox!.Visible(s.Notice != "");
        var empty = (Grid)noItems!;
        empty.Children.Clear();
        bool showEmpty = visible.Count == 0 && (s.Loaded || !string.IsNullOrEmpty(s.Notice)) && !fetching;
        empty.Visible(showEmpty);
        if (showEmpty)
        {
            var (glyph, headline, description) = s.Hidden.Count > 0 ? ("ShieldCheck", "这一页已全部过滤", "可以在过滤记录里查看命中的规则。") :
                AccountMode && s.Stale ? ("CloudOff", "账号列表暂时无法显示", "可以刷新重试，或直接查看站内列表。") :
                s.Query != "" ? ("SearchX", "没有找到匹配内容", s.Stale ? "暂时无法取得全站结果，请稍后重试。" : "试试更短的关键词，或直接粘贴链接。") :
                route == PageId.Dynamics && !HasProfile ? ("Rss", "登录后查看动态", "在这里查看关注的 UP 主发布的视频、图文和转发。") :
                route == PageId.Dynamics ? ("Rss", "暂时没有新动态", "可以稍后刷新，或查看站内完整动态。") :
                s.Followed && AccountMode && s.Filtered ? ("Radio", "关注的主播暂未开播", "切到「我的关注」可查看全部关注的直播间。") :
                s.Followed && AccountMode ? ("Heart", "还没有关注的直播间", "关注主播后刷新，就可以在这里看到他们。") :
                s.Followed ? ("Heart", "本机还没有关注主播", "可在直播卡片的右键菜单中加入本机关注。") :
                AccountMode ? (route == PageId.History ? "History" : "Clock3", "账号中暂无可显示的视频", "可以在站内列表查看所有类型的记录。") :
                route == PageId.History ? ("History", "还没有观看记录", prefs.StoreHistory ? "观看过的视频会显示在这里。" : "播放历史已关闭，可在设置中开启。") :
                route == PageId.Later ? ("Clock3", "稍后再看还是空的", "在视频菜单中选择“稍后再看”，也可以添加本地视频。") :
                ("CloudOff", "暂时没有可显示的内容", "可直接输入 BV 号、房间号或粘贴链接。");
            var panel = Stack(13, false, Icon(glyph, Accent, 36), Text(headline, 20, Body, true), Text(description, 14, Subtle, false, 2));
            panel.VerticalAlignment = Vertical.Center;
            panel.HorizontalAlignment = Horizontal.Center;
            if (s.Hidden.Count > 0)
            {
                panel.Children.Add(Primary("ShieldCheck", "查看过滤记录", () => Navigate(PageId.Rules)));
                if (s.HasMore)
                    panel.Children.Add(Plain("ChevronDown", "加载更多", () => LoadPage(true, false)));
            }
            else if (route == PageId.Dynamics && !HasProfile)
                panel.Children.Add(Primary("CircleUserRound", "登录哔哩哔哩", () => AccountClick(accountButton)));
            else if (AccountMode)
                panel.Children.Add(Plain(s.HasMore ? "ChevronDown" : "RefreshCw", s.HasMore ? "加载更多" : "刷新账号列表", () => LoadLibrary(s.HasMore)));
            else if (s.Followed)
                panel.Children.Add(Primary(null, "浏览直播", () => ChooseTopic(0, false)));
            else if (route is PageId.History or PageId.Later)
                panel.Children.Add(Plain("FolderOpen", "打开本地视频", () => Safe(PickLocalAsync)));
            else
                panel.Children.Add(Plain("RefreshCw", "重试", () => LoadPage(false, false)));
            foreach (FrameworkElement item in panel.Children)
                item.HorizontalAlignment = Horizontal.Center;
            empty.Add(panel);
        }
        var scroll = feedScroll;
        DispatcherQueue.TryEnqueue(() => { if (!closing && feedScroll == scroll) scroll.ChangeView(null, offset, null, true); });
    }

    void TileReady(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs e)
    {
        if (e.Element is not Grid tile || sender.ItemsSource is not IList<Review> list || e.Index >= list.Count)
            return;
        var review = list[e.Index];
        var item = review.Video;
        tile.Children.Clear();
        tile.RowDefinitions.Clear();
        tile.RowDefinitions.Add(new RowDefinition { Height = Star() });
        tile.RowDefinitions.Add(new RowDefinition { Height = new GridLength(78) });
        bool textPost = item.Kind == MediaKind.Post && item.Cover == "";
        var art = textPost ? TextPost(item) : Thumbnail(item, personal: AccountMode);
        if (!textPost)
        {
            var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            mask.GradientStops.Add(new GradientStop { Color = Rgb("061219", 0), Offset = 0 });
            mask.GradientStops.Add(new GradientStop { Color = Rgb("050C0D", 186), Offset = 1 });
            var shade = new Border { Height = 55, VerticalAlignment = Vertical.Bottom, Background = mask };
            art.Add(shade);
        }
        string counter = item.Views > 0 ? Display.Number(item.Views) : item.Kind == MediaKind.File ? "本地视频" : "";
        var metrics = Stack(5, true);
        if (counter != "")
        {
            metrics.Children.Add(Icon(item.IsLive ? "Eye" : "CirclePlay", White, 15));
            metrics.Children.Add(Text(counter, 12, White, true));
        }
        var record = AccountMode ? List.Personal.FirstOrDefault(x => x.Media == item) : null;
        int watched = record?.Seconds ?? (route == PageId.History && !AccountMode ? db.Watched(item) : 0);
        if (watched > 0)
        {
            bool done = item.Duration > 0 && watched >= item.Duration;
            metrics.Children.Add(Text(done ? "已看完" : "看到 " + Display.Duration(watched), 12, White, true));
            if (item.Duration > 0 && !item.IsLive)
            {
                double ratio = Math.Clamp(watched / (double)item.Duration, 0, 1);
                var progress = Matrix();
                progress.Height = 3;
                progress.IsHitTestVisible = false;
                progress.Background = Paint("FFFFFF", 56);
                progress.VerticalAlignment = Vertical.Bottom;
                progress.Margin = new Thickness(5, 0, 5, 1);
                progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
                progress.Add(new Border { Background = VideoAccent, CornerRadius = new CornerRadius(2) });
                AutomationProperties.SetName(progress, $"观看进度 {ratio:P0}");
                art.Add(progress);
            }
        }
        var right = item.IsLive ? item.Section : item.Duration > 0 ? Display.Duration(item.Duration) : "";
        var bottom = Split(metrics, Text(right, 12, White, true));
        bottom.Margin = new Thickness(11, 0, 11, 8);
        bottom.VerticalAlignment = Vertical.Bottom;
        art.Add(bottom);
        if (route == PageId.Ranking && item.Rank > 0)
            AddRank(art, item.Rank);
        if (route == PageId.Dynamics)
            AddPostBadge(art, item.Section);
        if (item.IsLive || review.Verdict.Suspect)
        {
            bool on = item.IsLive && !List.Stale && (route == PageId.Live && AccountMode ? item.OnAir == true : !AccountMode && !List.Followed && item.OnAir != false);
            var badge = Stack(5, true);
            if (on)
                badge.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Paint("FB6684") });
            badge.Children.Add(Text(on ? "直播中" : item.IsLive ? (List.Stale ? "待刷新" : item.OnAir == false && AccountMode ? "未开播" : "直播间") : "疑似推广", 12, White, true));
            var tag = PanelOf(badge, Paint("0B161E", 201), 6, Inset(9, 4));
            tag.VerticalAlignment = Vertical.Top;
            tag.HorizontalAlignment = Horizontal.Left;
            tag.Margin = new Thickness(10);
            art.Add(tag);
        }
        var click = new Button
        {
            Content = art,
            HorizontalAlignment = Horizontal.Stretch,
            VerticalAlignment = Vertical.Stretch,
            HorizontalContentAlignment = Horizontal.Stretch,
            VerticalContentAlignment = Vertical.Stretch,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Soft,
            CornerRadius = new CornerRadius(12)
        };
        click.Click += (_, _) => PlayFromList(item);
        BindPlayerIntent(click, item);
        AutomationProperties.SetName(click, (item.Kind == MediaKind.Post ? "查看动态 " : "播放 ") +
            (item.Rank > 0 ? $"第 {item.Rank} 名 " : "") + item.Title + " " + item.Author);
        AddContextMenu(click, item);
        tile.Add(click);
        if (item.Kind == MediaKind.Video)
        {
            var next = Btn("ListVideo", null, () => QueueVideo(item, false), White, Paint("101417", 205), "加入播放队列", icon: 16);
            next.HorizontalAlignment = Horizontal.Right;
            next.VerticalAlignment = Vertical.Top;
            next.Margin = new Thickness(8);
            next.Height = 32;
            next.Visible(false);
            click.PointerEntered += (_, _) => next.Visible(true);
            tile.PointerExited += (_, _) => next.Visible(false);
            tile.Add(next);
        }
        var block = Matrix("* a", "* a");
        block.Margin = new Thickness(0, 8, 0, 0);
        var title = Text(textPost ? (item.Author == "" ? "查看完整动态" : item.Author) : item.Title, 15, Body, true, 2);
        title.VerticalAlignment = Vertical.Top;
        title.LineHeight = 21;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.Tapped += (_, _) => PlayFromList(item);
        BindVideoPress(title, item);
        AddContextMenu(title, item);
        ToolTipService.SetToolTip(title, item.Title);
        block.Add(title, 0, 0, 2);
        string age = record is { Viewed: > 0 } ? Display.Age(record.Viewed) + (route == PageId.History ? "观看" : "加入") : item.IsLive ? "" : Display.Age(item.Created);
        var sub = Text(textPost ? (age == "" ? "查看动态" : age + "  ·  查看动态") : item.Author + (age != "" ? "  ·  " + age : ""), 13, Subtle);
        block.Add(sub, 0, 1);
        Button options;
        if (item.IsLive)
            options = FollowButton(item);
        else
        {
            options = Btn("Ellipsis", null, tip: "更多操作", icon: 18);
            options.Click += (_, _) => Actions(item).ShowAt(options);
        }
        options.MinWidth = 27;
        options.Height = 27;
        options.Padding = new Thickness(3);
        options.Margin = new Thickness(5, 0, 0, 0);
        block.Add(options, 1, 1);
        tile.Add(block, 0, 1);
    }

    long scrollingUntil;
    async Task WaitForScroll(CancellationToken token)
    {
        while (scrollingUntil > Environment.TickCount64)
            await Task.Delay(95, token);
    }
    Grid Thumbnail(Item item, int decode = 640, bool offline = false, bool personal = false)
    {
        var art = Matrix();
        art.Background = Soft;
        art.CornerRadius = new CornerRadius(11);
        art.Add(Icon(item.IsLive ? "Radio" : item.Kind == MediaKind.File ? "FileVideo" : "Film", Quiet, 26));
        if (string.IsNullOrWhiteSpace(item.Cover))
            return art;
        var image = new Image { Stretch = Stretch.UniformToFill };
        art.Add(image);
        CancellationTokenSource? load = null;
        image.Loaded += async (_, _) =>
        {
            if (image.Source != null)
            {
                loadedCovers[item.Cover] = new(image);
                return;
            }
            if (load != null || closing)
                return;
            load = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var ct = load.Token;
            try
            {
                await WaitForScroll(ct);
                if (feedScroll is { IsLoaded: true } scroll && image.XamlRoot == scroll.XamlRoot && image.IsLoaded)
                {
                    double y = image.TransformToVisual(scroll).TransformPoint(default).Y;
                    if (y > scroll.ActualHeight || y + image.ActualHeight < 0)
                        await Task.Delay(110, ct);
                }
                var targetWidth = PlaybackPolicy.ThumbnailWidth(prefs, image.ActualWidth, image.XamlRoot?.RasterizationScale ?? 1, decode);
                var bitmap = await ThumbnailBitmap(item.Cover, memoryTight ? Math.Min(320, targetWidth) : targetWidth, offline, personal, ct);
                if (bitmap == null || ct.IsCancellationRequested)
                    return;
                image.Source = bitmap;
                loadedCovers[item.Cover] = new(image);
                if (prefs.Performance == PerformanceMode.Smooth && FadeDuration > 0)
                    Fade(image, 0, 1, FadeDuration);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException) { }
        };
        image.Unloaded += (_, _) =>
        {
            load?.Cancel();
            load?.Dispose();
            load = null;
            if (loadedCovers.TryGetValue(item.Cover, out var entry) && (!entry.TryGetTarget(out var shown) || shown == image))
                loadedCovers.Remove(item.Cover);
        };
        return art;
    }
    static async Task<BitmapImage> Decode(byte[] bytes, int decode)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage { DecodePixelWidth = decode };
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    void AddContextMenu(FrameworkElement anchor, Item item, Action? play = null)
    {
        // Use the current library state, and build menu items only on demand.
        anchor.ContextRequested += (_, args) =>
        {
            if (closing || modal)
                return;
            var menu = Actions(item, play);
            if (args.TryGetPosition(anchor, out var point))
                menu.ShowAt(anchor, point);
            else
                menu.ShowAt(anchor);
            args.Handled = true;
        };
    }
    MenuFlyout Actions(Item item, Action? play = null)
    {
        var menu = new MenuFlyout();
        void AddAction(string name, Action action)
        {
            var entry = new MenuFlyoutItem { Text = name };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
        if (item.Kind == MediaKind.Post)
        {
            AddAction("查看完整动态", () => PlayFromList(item));
            if (item.Cover != "")
                AddAction("保存封面…", () => Safe(() => SaveCover(item)));
            if (item.PublicUrl is string postUrl)
                AddAction("复制动态链接", () => { ToClipboard(postUrl); Toast("已复制动态链接"); });
            return menu;
        }
        AddAction(item.IsLive ? "进入直播间" : "播放", play ?? (() => PlayFromList(item)));
        if (item.AuthorId > 0)
            AddAction("UP 主主页", () => AuthorPage(item));
        if (route == PageId.Dynamics && List.Personal.FirstOrDefault(e => e.Media == item)?.DynamicId is { Length: > 0 } post)
            AddAction("查看原动态", () => OpenPost(post));
        if (!item.IsLive)
        {
            AddAction("下一条播放", () => QueueVideo(item, true));
            AddAction("加入播放队列", () => QueueVideo(item, false));
            if (item.Kind == MediaKind.Video && HasProfile)
            {
                if (AccountMode && route == PageId.Later)
                    AddAction("站内管理稍后再看", OpenAccountPage);
                else
                    AddAction("在播放页管理账号稍后再看", () => { (play ?? (() => PlayFromList(item)))(); Toast("在画面下方点击“稍后再看”可更新账号列表"); });
            }
            AddAction(db.Contains(PageId.Later, item) ? "移出本机稍后再看" : "加入本机稍后再看", () => Later(item));
        }
        else
        {
            if (HasProfile)
                AddAction("管理账号关注", () => ManageFollow(item));
            AddAction(db.Contains(PageId.Live, item) ? "取消本机关注" : "加入本机关注", () => Follow(item, null));
        }
        if (item.Cover != "")
            AddAction("保存封面…", () => Safe(() => SaveCover(item)));
        if (!item.IsLive)
            AddAction("缓存视频…", () => Safe(() => AddDownload(item)));
        if (item.PublicUrl is string link)
        {
            AddAction("复制链接", () => { ToClipboard(link); Toast("已复制链接"); });
            AddAction("在 B 站打开", () => OpenUrl(link));
        }
        if (play == null && route == PageId.History && !AccountMode)
            AddAction("移除这条记录", () => { db.Remove(PageId.History, item); LocalPage(); });
        if (play == null && PublicVideos && item is { Kind: MediaKind.Video, AllowFilter: true })
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (prefs.Filtering != FilterLevel.Off)
                AddAction("隐藏这条视频", () => ApplyFilterAction(FilterEdit.Hide(prefs, item), "已隐藏，可在过滤规则中恢复"));
            if (item.AuthorId > 0)
            {
                bool trusted = prefs.TrustedAuthors.Contains(item.AuthorId);
                AddAction(trusted ? "移出 UP 主白名单" : "加入 UP 主白名单", () =>
                {
                    var next = trusted ? prefs with { TrustedAuthors = [.. prefs.TrustedAuthors.Where(v => v != item.AuthorId)] } :
                        FilterEdit.Add(prefs, RuleKind.Trust, item.AuthorId.ToString()).Value;
                    ApplyFilterAction(next, trusted ? "已移出白名单" : "已加入白名单，仍遵守手动规则和来源推广标记");
                });
                AddAction("屏蔽该 UP 主", () => Safe(() => BlockAuthor(item)));
            }
        }
        return menu;
    }
    void Later(Item item)
    {
        bool exists = db.Contains(PageId.Later, item);
        if (exists)
            db.Remove(PageId.Later, item);
        else
            db.Add(PageId.Later, item);
        Toast(exists ? "已移出本机稍后再看" : "已加入本机稍后再看");
        if (laterSource is { Profile: null, Group: null } source)
        {
            var local = db.Library(PageId.Later);
            ChangeLaterSource(LaterList(null, source.Query, source.Query == "" ? local : LocalStore.Match(local, source.Query), []));
        }
        if (route == PageId.Later && !AccountMode)
            LocalPage();
        if (OnWatch)
            RefreshLaterAction();
    }
    void Follow(Item item, Button? button)
    {
        bool exists = db.Contains(PageId.Live, item);
        if (exists)
            db.Remove(PageId.Live, item);
        else
            db.Add(PageId.Live, item);
        Toast(exists ? "已取消本机关注" : "已在本机关注直播间");
        if (button != null)
        {
            button.Content = Icon("Heart", !exists ? Accent : Subtle, 17, !exists);
            Help(button, exists ? "关注直播间" : "取消本机关注");
        }
        if (route == PageId.Live && List.Followed && !AccountMode)
            LocalPage();
        if (OnWatch)
            RefreshFollowAction();
    }
    async Task BlockAuthor(Item item)
    {
        if (!await Ask("屏蔽这位 UP 主？", $"会隐藏「{item.Author}」发布的视频。仅按 UID {item.AuthorId} 匹配，稍后再看和历史记录不受影响。", "屏蔽"))
            return;
        ApplyFilterAction(FilterEdit.Add(prefs, RuleKind.Block, item.AuthorId.ToString()).Value,
            prefs.Filtering == FilterLevel.Off ? "已保存，开启过滤后生效" : "已屏蔽，可在过滤规则中撤销");
    }
}
