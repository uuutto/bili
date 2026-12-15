#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task FilterChecks()
    {
        var source = List;
        Item Make(int id, string title, string author) => new()
        {
            Id = "av" + id, Kind = MediaKind.Video, Title = title, Author = author, AuthorId = id
        };
        var ad = Make(101, "【 广 告 】轻便相机新品介绍", "影像实验室");
        var partner = Make(102, "通勤耳机的七天体验", "声场笔记") with { Description = "品牌合作，点击购买" };
        var video = Make(103, "在海边等一场日落", "周末摄影") with { Description = "限量试用码" };
        var manual = Make(104, "一周桌面改造记录", "木工日记");
        source.Items = [ad, partner, video, manual, Make(105, "春日上新活动", "春日商店") with { Promotion = true }];
        source.Loaded = true;
        source.HasMore = false;
        ApplyFeed(false);
        var original = feedReviews[partner.Key];
        SetPreference(prefs with { Volume = 47 });
        ApplyFeed(true);
        AssertQA(ReferenceEquals(feedReviews[partner.Key], original), "volume change does not reevaluate unchanged public videos");
        AssertQA(source.Hidden.Count == 2 && feedReviews[partner.Key].Verdict.Suspect, "standard classification in public feed");
        var menu = Actions(manual).Items.OfType<MenuFlyoutItem>().Select(i => i.Text).ToList();
        AssertQA(menu.Contains("隐藏这条视频") && menu.Contains("加入 UP 主白名单"), "public context menu exposes local controls");
        ApplyFilterAction(FilterEdit.Hide(prefs, manual), "已隐藏，可在过滤规则中恢复");
        AssertQA(source.Hidden.Count == 3 && db.LoadPreferences().HiddenVideos.Contains(manual.Key), "one-click hide refreshes current feed and persists");
        Navigate(PageId.Rules);
        await Until(() => toast.Visibility == Visibility.Collapsed, 4200);
        await Capture("filter-page");
        Button Find(string title) => Descendant<Button>(pageHost, b => AutomationProperties.GetName(b).StartsWith(title, StringComparison.Ordinal))
            ?? throw new Exception("Missing filter control " + title);
        async Task Click(string title)
        {
            await Until(() => Descendant<Button>(pageHost, b => b.IsLoaded && AutomationProperties.GetName(b).StartsWith(title, StringComparison.Ordinal)) != null, 3000);
            InvokeButton(Find(title));
        }
        await Click("恢复 一周桌面");
        await Until(() => !prefs.HiddenVideos.Contains(manual.Key));
        AssertQA(source.Hidden.Count == 2, "restoring one item updates count");
        await Click("疑似推广");
        await Click("隐藏 通勤耳机");
        await Until(() => prefs.HiddenVideos.Contains(partner.Key));
        AssertQA(source.Hidden.Count == 3, "suspect can be hidden without blocking its creator");
        await Click("已过滤");
        await Click("恢复 通勤耳机");
        await Until(() => !prefs.HiddenVideos.Contains(partner.Key));
        await Click("添加规则");
        await Until(() => currentDialog?.IsLoaded == true);
        var mode = Descendant<ComboBox>(currentDialog!, c => AutomationProperties.GetName(c) == "规则类型")!;
        var input = Descendant<TextBox>(currentDialog!, t => AutomationProperties.GetName(t) == "规则内容")!;
        mode.SelectedIndex = 1;
        input.Text = "试用码\r\n报名优惠\r\n试用码";
        await Until(() => currentDialog!.IsPrimaryButtonEnabled && Descendant<TextBlock>(currentDialog, t => t.Text.Contains(video.Title)) != null, 4000);
        await Capture("filter-preview", currentDialog);
        AssertQA(prefs.DescriptionWords.Length == 0 && source.Hidden.Count == 2, "preview does not mutate feed or preferences");
        currentDialog!.Hide();
        await Until(() => !modal);
        AssertQA(prefs.DescriptionWords.Length == 0, "cancel discards batch");
        await Click("添加规则");
        await Until(() => currentDialog?.IsLoaded == true);
        mode = Descendant<ComboBox>(currentDialog!, c => AutomationProperties.GetName(c) == "规则类型")!;
        input = Descendant<TextBox>(currentDialog!, t => AutomationProperties.GetName(t) == "规则内容")!;
        mode.SelectedIndex = 2;
        input.Text = "123\n-7";
        await Task.Delay(380);
        AssertQA(!currentDialog!.IsPrimaryButtonEnabled, "malformed UID prevents confirmation");
        mode.SelectedIndex = 1;
        input.Text = "试用码\n报名优惠\n试用码";
        await Until(() => currentDialog!.IsPrimaryButtonEnabled);
        InvokeButton(Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton")!);
        await Until(() => !modal && prefs.DescriptionWords.Length == 2);
        AssertQA(source.Hidden.Count == 3 && db.LoadPreferences().DescriptionWords.Length == 2, "batch commits once with duplicates removed");
        await Click("严格");
        await Until(() => prefs.Filtering == FilterLevel.Strict);
        AssertQA(source.Hidden.Count == 4, "strict hides cooperation with buying prompt");
        RefreshRules(FilterEdit.Add(prefs, RuleKind.Trust, "102").Value);
        AssertQA(source.Hidden.Count == 3 && !source.Hidden.Any(x => x.Video == partner), "trusted creator restored");
        await Click("我的规则");
        await Task.Delay(320);
        SetPreference(prefs with { Brightness = Brightness.Dark, Palette = "iris" }, true);
        await Until(() => toast.Visibility == Visibility.Collapsed, 4200);
        await Capture("filter-rules");
        await Click("移除 试用码");
        await Until(() => prefs.DescriptionWords.Length == 1);
        AssertQA(source.Hidden.Count == 2, "rule removal rechecks current items");
        AppWindow.Resize(new SizeInt32((int)(570 * Scale), (int)(560 * Scale)));
        await Task.Delay(400);
        await Click("已过滤");
        await Capture("filter-narrow");
        AssertQA(Find("添加规则").ActualWidth > 50 && Find("已过滤").ActualWidth > 40, "narrow controls accessible");
        RefreshRules(prefs with { Words = Enumerable.Range(1, 42).Select(i => "过滤样例" + i).ToArray() });
        await Click("我的规则");
        await Until(() => Descendant<TextBox>(pageHost, t => AutomationProperties.GetName(t) == "搜索过滤记录")?.IsLoaded == true);
        var query = Descendant<TextBox>(pageHost, t => AutomationProperties.GetName(t) == "搜索过滤记录")!;
        AssertQA(Descendant<Button>(pageHost, b => AutomationProperties.GetName(b) == "移除 过滤样例42") == null, "large list builds the first twenty entries only");
        query.Text = "样例42";
        await Click("移除 过滤样例42");
        await Until(() => prefs.Words.Length == 41);
        AssertQA(!prefs.Words.Contains("过滤样例42"), "search reaches rules beyond visible batch");
        await Until(() => Descendant<TextBox>(pageHost, t => t.Text == "样例42")?.IsLoaded == true, 2500);
        AssertQA(Descendant<TextBlock>(pageHost, t => t.Text == "没有匹配的记录") != null, "search remains active after removal");
        await Click("关闭");
        await Until(() => prefs.Filtering == FilterLevel.Off);
        AssertQA(source.Hidden.Count == 0 && prefs.Words.Length == 41, "off mode keeps rules but reveals every item");
        await Click("严格");
        await Until(() => prefs.Filtering == FilterLevel.Strict);
        Navigate(PageId.Home);
        AssertQA(List.Hidden.Count == 2 && !feedReviews[partner.Key].Verdict.Suspect, "return to feed uses latest preferences");
        db.Add(PageId.Later, ad);
        Navigate(PageId.Later);
        AssertQA(List.Hidden.Count == 0 && Actions(ad).Items.OfType<MenuFlyoutItem>().All(i => i.Text != "隐藏这条视频"), "personal page and menu remain unfiltered");
    }
}
#endif
