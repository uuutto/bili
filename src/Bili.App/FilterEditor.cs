namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task AddFilterRules()
    {
        if (modal || closing) return;
        var baseline = CurrentRules.Inspect(pages[ruleSource].Items);
        var mode = new ComboBox
        {
            ItemsSource = new[] { "标题关键词", "简介关键词", "屏蔽 UP 主", "UP 主白名单" },
            SelectedIndex = 0, HorizontalAlignment = Horizontal.Stretch
        };
        AutomationProperties.SetName(mode, "规则类型");
        var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Height = 112, PlaceholderText = "每行一个关键词，支持粘贴多行" };
        AutomationProperties.SetName(input, "规则内容");
        var tip = Text("", 13, Subtle, false, 0);
        var status = Text("", 14, Accent, true, 0);
        var samples = Stack(6);
        var body = Stack(12, false, mode, input, tip, Rule(), status, samples);
        body.Width = Math.Clamp(root.ActualWidth - 142, 294, 416);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        void Preview()
        {
            timer.Stop();
            if (currentDialog == null || !ReferenceEquals(currentDialog.Content, body)) return;
            samples.Children.Clear();
            var edit = FilterEdit.Add(prefs, (RuleKind)mode.SelectedIndex, input.Text);
            currentDialog.IsPrimaryButtonEnabled = edit.Error == null;
            if (edit.Error != null)
            {
                status.Text = input.Text.Trim().Length == 0 ? "输入后可预览对本页的影响" : edit.Error;
                return;
            }
            if (prefs.Filtering == FilterLevel.Off)
            {
                status.Text = $"新增 {edit.Count} 条规则，开启过滤后生效";
                return;
            }
            var after = new RuleSet(edit.Value);
            int hide = 0, show = 0, unmark = 0;
            foreach (var (item, old) in baseline)
            {
                var next = after.Evaluate(item);
                string change;
                if (old.Hidden != next.Hidden)
                {
                    if (next.Hidden) { hide++; change = "隐藏"; }
                    else { show++; change = "恢复"; }
                }
                else if (old.Suspect && !next.Suspect) { unmark++; change = "取消标记"; }
                else continue;
                if (samples.Children.Count < 3)
                    samples.Children.Add(Text(change + "  ·  " + item.Title, 13, Body));
            }
            status.Text = $"新增 {edit.Count} 条规则    ·    本页隐藏 {hide} 条，恢复 {show} 条" +
                (unmark == 0 ? "" : $"，取消标记 {unmark} 条");
        }
        void Schedule()
        {
            if (currentDialog == null || !ReferenceEquals(currentDialog.Content, body)) return;
            currentDialog.IsPrimaryButtonEnabled = false;
            timer.Stop();
            timer.Start();
        }
        void ModeChanged()
        {
            input.PlaceholderText = mode.SelectedIndex < 2 ? "每行一个关键词，支持粘贴多行" : "每行一个数字 UID";
            tip.Text = mode.SelectedIndex switch
            {
                0 => "每条最多 45 个字符，忽略大小写和全半角差异。一次最多 100 条。",
                1 => "仅匹配列表已提供的简介，不会额外加载视频页面。一次最多 100 条。",
                2 => "按 UID 屏蔽，并从白名单移除同一位 UP 主。",
                _ => "跳过自动文字识别，解除对该 UID 的屏蔽。手动规则与来源推广标记仍生效。"
            };
            Schedule();
        }
        timer.Tick += (_, _) => Preview();
        mode.SelectionChanged += (_, _) => ModeChanged();
        input.TextChanged += (_, _) => Schedule();
        var dialog = Dialog("添加过滤规则", body, "添加", preferSave: true);
        ModeChanged();
        Preview();
        ContentDialogResult result;
        try { result = await dialog; }
        finally { timer.Stop(); }
        if (result != ContentDialogResult.Primary || closing) return;
        var final = FilterEdit.Add(prefs, (RuleKind)mode.SelectedIndex, input.Text);
        if (final.Error != null) { Toast(final.Error); return; }
        SelectFilterTab(2);
        SetPreference(final.Value);
        RenderRules();
        Toast($"已添加 {final.Count} 条规则");
    }
}
