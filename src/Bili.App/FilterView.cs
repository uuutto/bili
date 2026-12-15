namespace Bili.Desktop;

internal sealed partial class Shell
{
    int filterTab;
    string filterQuery = "";
    int filterLimit = 20;
    void SelectFilterTab(int index)
    {
        filterTab = index;
        filterQuery = "";
        filterLimit = 20;
    }
    sealed record FilterRow(string Name, string Detail, string ActionText, Action Execute);

    void ApplyFilterAction(Preferences value, string message)
    {
        if (!PublicVideos || closing || modal) return;
        RememberScroll();
        SetPreference(value);
        ApplyFeed(true);
        Toast(message);
    }

    void RefreshRules(Preferences value)
    {
        double offset = route == PageId.Rules && pageHost.Child is Grid page &&
            page.Children[1] is ScrollViewer viewer ? viewer.VerticalOffset : 0;
        SetPreference(value);
        RenderRules();
        if (offset > 0 && pageHost.Child is Grid updated && updated.Children[1] is ScrollViewer scroll)
            DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, offset, null, true));
    }

    void RenderRules()
    {
        var home = pages[ruleSource];
        var title = primaryNav.First(link => link.Id == ruleSource).Title;
        var reviews = CurrentRules.Inspect(home.Items);
        home.Hidden = reviews.Where(r => r.Verdict.Hidden).ToList();
        var suspects = reviews.Where(r => r.Verdict.Suspect).ToList();
        UpdateTop();
        var list = BeginPage("过滤规则", Btn("ArrowLeft", "返回" + title, () => Navigate(ruleSource), Subtle));
        var controls = Chips(["标准", "严格", "关闭"], (int)prefs.Filtering,
            i => RefreshRules(prefs with { Filtering = (FilterLevel)i }));
        string description = prefs.Filtering switch
        {
            FilterLevel.Standard => "隐藏明确标注的广告和推广。带合作说明的视频只做标记。",
            FilterLevel.Strict => "同时出现合作说明和购买引导时也会隐藏。",
            _ => "所有过滤已暂停。你仍可管理本机规则。"
        };
        list.Children.Add(Split(controls, Primary("Plus", "添加规则", () => Safe(AddFilterRules))));
        list.Children.Add(Stack(5, false, Text(description, 14, Body, false, 0),
            Text("适用于发现、热门、排行榜和视频搜索。动态、个人记录和直播不受影响。", 13, Subtle, false, 0)));
        list.Children.Add(Rule());
        int count = prefs.Words.Length + prefs.DescriptionWords.Length + prefs.TrustedAuthors.Length +
            prefs.BlockedAuthors.Length + prefs.HiddenVideos.Length + prefs.Exceptions.Length;
        var tabs = Chips([$"已过滤 {home.Hidden.Count}", $"疑似推广 {suspects.Count}", $"我的规则 {count}"], filterTab, i =>
        {
            SelectFilterTab(i);
            RenderRules();
        });
        list.Children.Add(tabs);
        var rows = new List<FilterRow>();
        if (filterTab != 2)
        {
            list.Children.Add(Text($"来自「{title}」当前已加载的 {reviews.Count} 条内容", 13, Subtle));
            foreach (var review in filterTab == 0 ? home.Hidden : suspects)
            {
                var item = review.Video;
                string detail = review.Verdict.Explanation + (item.Author.Length > 0 ? "    ·    " + item.Author : "") +
                    (item.AuthorId > 0 ? "    UID " + item.AuthorId : "");
                bool hidden = review.Verdict.Hidden;
                rows.Add(new(item.Title, detail, hidden ? "恢复" : "隐藏", () =>
                    RefreshRules(hidden ? FilterEdit.Restore(prefs, item) : FilterEdit.Hide(prefs, item))));
            }
        }
        else
        {
            list.Children.Add(Text("白名单跳过自动文字识别。来源标注的推广和手动规则仍会生效。", 13, Subtle, false, 0));
            rows.AddRange(SavedFilterRows(home.Items));
        }
        if (rows.Count == 0)
        {
            list.Children.Add(Text(filterTab switch
            {
                0 => "本页没有隐藏的视频",
                1 => "本页没有疑似推广",
                _ => "还没有自定义规则。可以批量添加关键词或 UID。"
            }, 14, Subtle, false, 0));
            return;
        }
        ShowFilterRows(list, rows);
    }

    IEnumerable<FilterRow> SavedFilterRows(List<Item> items)
    {
        foreach (var term in prefs.Words)
            yield return new(term, "标题关键词", "移除", () => RefreshRules(prefs with { Words = [.. prefs.Words.Where(t => t != term)] }));
        foreach (var term in prefs.DescriptionWords)
            yield return new(term, "简介关键词", "移除", () => RefreshRules(prefs with { DescriptionWords = [.. prefs.DescriptionWords.Where(t => t != term)] }));
        Dictionary<long, string> creators = [];
        Dictionary<string, string> titles = [];
        foreach (var item in items)
        {
            creators.TryAdd(item.AuthorId, item.Author);
            titles.TryAdd(item.Key, item.Title);
        }
        string Creator(long uid) => (creators.GetValueOrDefault(uid) + "  UID " + uid).Trim();
        foreach (var uid in prefs.BlockedAuthors)
            yield return new(Creator(uid), "已屏蔽 UP 主", "移除", () => RefreshRules(prefs with { BlockedAuthors = [.. prefs.BlockedAuthors.Where(v => v != uid)] }));
        foreach (var uid in prefs.TrustedAuthors)
            yield return new(Creator(uid), "UP 主白名单", "移除", () => RefreshRules(prefs with { TrustedAuthors = [.. prefs.TrustedAuthors.Where(v => v != uid)] }));
        string Video(string key) => titles.GetValueOrDefault(key) ?? key.Replace("Video:", "");
        foreach (var key in prefs.HiddenVideos)
            yield return new(Video(key), "手动隐藏    ·    " + key.Replace("Video:", ""), "移除", () => RefreshRules(prefs with { HiddenVideos = [.. prefs.HiddenVideos.Where(v => v != key)] }));
        foreach (var key in prefs.Exceptions)
            yield return new(Video(key), "已恢复的例外    ·    " + key.Replace("Video:", ""), "撤销恢复", () => RefreshRules(prefs with { Exceptions = [.. prefs.Exceptions.Where(v => v != key)] }));
    }

    void ShowFilterRows(StackPanel list, List<FilterRow> entries)
    {
        var results = Stack(10);
        List<FilterRow> Matched() => filterQuery == "" ? entries :
            entries.Where(r => r.Name.Contains(filterQuery, StringComparison.OrdinalIgnoreCase) ||
                r.Detail.Contains(filterQuery, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = Matched();
        int shown = 0;
        var more = Btn("ChevronDown", "加载更多", fg: Body, bg: Soft);
        more.Click += (_, _) => { filterLimit += 20; Append(); };
        more.HorizontalAlignment = Horizontal.Center;
        void Append()
        {
            int end = Math.Min(matches.Count, filterLimit);
            for (; shown < end; shown++)
            {
                var row = matches[shown];
                var action = Plain(row.ActionText == "恢复" ? "Undo2" : "X", row.ActionText, row.Execute);
                AutomationProperties.SetName(action, row.ActionText + " " + row.Name);
                var host = Setting(row.Name, row.Detail, action);
                Help(host, row.Name);
                results.Children.Add(host);
            }
            more.Visible(shown < matches.Count);
            if (matches.Count == 0) results.Children.Add(Text("没有匹配的记录", 14, Subtle));
        }
        if (entries.Count > 6 || filterQuery.Length > 0)
        {
            var search = new TextBox { PlaceholderText = "搜索规则、标题或 UID", Text = filterQuery };
            AutomationProperties.SetName(search, "搜索过滤记录");
            search.TextChanged += (_, _) =>
            {
                filterQuery = search.Text.Trim();
                filterLimit = 20;
                matches = Matched();
                results.Children.Clear();
                shown = 0;
                Append();
            };
            list.Children.Add(search);
        }
        Append();
        list.Children.Add(results);
        list.Children.Add(more);
    }
}
