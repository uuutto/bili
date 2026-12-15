using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    IEnumerable<PageId> OrderedLinks() => prefs.NavOrder.Concat(primaryNav.Select(x => x.Id))
        .Distinct().Where(id => primaryNav.Any(x => x.Id == id));

    async Task EditNav()
    {
        var order = OrderedLinks().ToList();
        var disabled = prefs.HiddenLinks.ToHashSet();
        var box = Stack(4);
        void Draw()
        {
            box.Children.Clear();
            foreach (var page in order)
            {
                var link = primaryNav.First(x => x.Id == page);
                var check = new CheckBox { Content = link.Title, IsChecked = !disabled.Contains(page), IsEnabled = page != PageId.Home };
                check.Checked += (_, _) => disabled.Remove(page);
                check.Unchecked += (_, _) => disabled.Add(page);
                Button Move(int delta)
                {
                    var button = Btn(delta < 0 ? "ChevronUp" : "ChevronDown", null, () =>
                    {
                        int index = order.IndexOf(page);
                        order.RemoveAt(index);
                        order.Insert(index + delta, page);
                        Draw();
                    }, Subtle, tip: (delta < 0 ? "上移" : "下移") + link.Title);
                    button.IsEnabled = order.IndexOf(page) + delta >= 0 && order.IndexOf(page) + delta < order.Count;
                    return button;
                }
                box.Children.Add(Split(check, Stack(6, true, Move(-1), Move(1))));
            }
        }
        Draw();
        var scroller = Scroll(box);
        scroller.MaxHeight = Math.Clamp(height - 245, 140, 340);
        scroller.Width = 305;
        if (await Dialog("自定义侧栏", scroller, "保存") != ContentDialogResult.Primary) return;
        SetPreference(prefs with { NavOrder = order.ToArray(), HiddenLinks = disabled.Where(id => id != PageId.Home).ToArray() });
        RenderNav();
    }

    async Task ChooseAccent()
    {
        var picker = new ColorPicker { Color = Accent.Color, IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = false, IsHexInputVisible = true, IsColorSliderVisible = true,
            IsMoreButtonVisible = false, IsColorSpectrumVisible = true };
        var clear = new CheckBox { Content = "恢复配色默认强调色" };
        if (await Dialog("自定义强调色", Stack(10, false, picker, clear), "保存") != ContentDialogResult.Primary) return;
        var c = picker.Color;
        SetPreference(prefs with { AccentHex = clear.IsChecked == true ? "" : $"{c.R:X2}{c.G:X2}{c.B:X2}" }, true);
        RenderSettings();
    }

    void LayoutSettings(StackPanel list)
    {
        list.Children.Add(Setting("侧栏项目", "调整入口顺序，隐藏不常用的页面。", Plain("SlidersHorizontal", "自定义", () => Safe(EditNav))));
        var columns = new ComboBox { ItemsSource = new[] { "自动", "2 列", "3 列", "4 列", "5 列", "6 列" }, MinWidth = 110,
            SelectedIndex = Math.Clamp(prefs.CardColumns - 1, 0, 5) };
        AutomationProperties.SetName(columns, "视频列数");
        columns.SelectionChanged += (_, _) =>
        {
            if (columns.SelectedIndex >= 0)
                SetPreference(prefs with { CardColumns = columns.SelectedIndex == 0 ? 0 : columns.SelectedIndex + 1 });
        };
        list.Children.Add(Setting("视频列数", "随窗口宽度限制最大列数，保持标题可读。", columns));
        list.Children.Add(Setting("卡片间距", "同时调整行距和列距。", Chips(["紧凑", "默认", "宽松"], prefs.CardSpace, i =>
        {
            SetPreference(prefs with { CardSpace = i });
            RenderSettings();
        })));
        list.Children.Add(Setting("纯黑背景", "在深色外观下使用纯黑底色。", Toggle(prefs.BlackPaper, "纯黑背景", v =>
            SetPreference(prefs with { BlackPaper = v }, true))));
        list.Children.Add(Setting("强调色", "自定义主要按钮和选中标记。", Plain("Palette", "选择颜色", () => Safe(ChooseAccent))));
        list.Children.Add(Setting("磨砂侧栏", "使用系统亚克力效果，节能模式自动关闭。", Toggle(prefs.Glass, "磨砂侧栏", v =>
        {
            SetPreference(prefs with { Glass = v });
            RenderNav();
        })));
        list.Children.Add(Setting("记住公开搜索词", "仅保留最近 12 个关键词，关闭即清除。", Toggle(prefs.KeepSearch, "记住公开搜索词", v =>
            SetPreference(prefs with { KeepSearch = v, RecentTerms = v ? prefs.RecentTerms : [] }))));
    }

    Popup? suggestions;
    void CloseSuggestions()
    {
        if (suggestions == null) return;
        suggestions.IsOpen = false;
        suggestions.Child = null;
        suggestions = null;
    }
    void Suggest()
    {
        CloseSuggestions();
        if (closing || search.FocusState == FocusState.Unfocused || search.XamlRoot == null || !Browsing || !PublicFeed ||
            OnWatch || modal || !foreground || searchSurface is not { ActualWidth: > 150 } anchor) return;
        string word = search.Text.Trim();
        if (word.Length > 0 && word == List.Query || word.Length > 80 || word.Contains("://")) return;
        var history = prefs.KeepSearch ? prefs.RecentTerms : [];
        var words = history.Where(t => t.Contains(word, StringComparison.OrdinalIgnoreCase))
            .Concat(word.Length < 1 ? [] : List.Items.Take(150).SelectMany(i => new[] { i.Author, i.Title })
                .Where(t => t.Length is > 0 and <= 80 && t.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        if (words.Length == 0) return;
        var stack = Stack(2);
        foreach (var term in words)
        {
            var button = Btn(history.Contains(term) ? "History" : "Search", ClipText(term, Math.Max(6, (int)(anchor.ActualWidth - 75) / 15)), () =>
            {
                search.Text = term;
                CloseSuggestions();
                RunSearch();
            }, Body, tip: term, strong: false);
            button.AllowFocusOnInteraction = false;
            button.HorizontalAlignment = Horizontal.Stretch;
            button.HorizontalContentAlignment = Horizontal.Left;
            stack.Children.Add(button);
        }
        if (history.Length > 0)
        {
            var clear = Btn("Trash2", "清除搜索记录", () =>
            {
                SetPreference(prefs with { RecentTerms = [] });
                CloseSuggestions();
            }, Subtle);
            clear.AllowFocusOnInteraction = false;
            stack.Children.Add(clear);
        }
        var box = PanelOf(stack, Paper, 12, new Thickness(6));
        box.BorderBrush = Line;
        box.BorderThickness = new Thickness(1);
        box.Width = anchor.ActualWidth;
        var origin = anchor.TransformToVisual(root).TransformPoint(default);
        suggestions = new Popup { XamlRoot = root.XamlRoot, Child = box,
            HorizontalOffset = origin.X, VerticalOffset = origin.Y + anchor.ActualHeight + 4, IsOpen = true };
    }
    void RememberTerm(string term)
    {
        if (!prefs.KeepSearch || !PublicFeed || term.Length is < 1 or > 80 || term.Contains("://")) return;
        prefs = prefs with { RecentTerms = prefs.RecentTerms.Prepend(term).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray() };
        db.Save(prefs);
    }
    void LoadingCards(Grid host)
    {
        int count = Math.Max(1, columns);
        var grid = Matrix(string.Join(" ", Enumerable.Repeat("*", count)), "a a");
        grid.ColumnSpacing = layout?.MinColumnSpacing ?? 18;
        grid.RowSpacing = 22;
        for (int i = 0; i < count * 2; i++)
        {
            var art = new Border { CornerRadius = new CornerRadius(11), Background = Soft, Height = Math.Max(88, cardWidth * 9 / 16) };
            var title = new Border { CornerRadius = new CornerRadius(5), Height = 13, Background = Soft, Margin = new Thickness(0, 3, 30, 0) };
            var author = new Border { CornerRadius = new CornerRadius(5), Height = 11, Background = Soft, Width = 90, HorizontalAlignment = Horizontal.Left };
            grid.Add(Stack(9, false, art, title, author), i % count, i / count);
        }
        grid.Tag = "skeleton";
        grid.VerticalAlignment = Vertical.Top;
        host.Children.Add(grid);
    }
}
