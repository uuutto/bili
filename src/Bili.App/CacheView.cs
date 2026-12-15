using Windows.Storage;
using Windows.Storage.Pickers;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    sealed record JobRow(StackPanel View, ProgressBar Bar, TextBlock Label, JobState State, bool Expired);
    sealed class CachePanel
    {
        public readonly Dictionary<string, JobRow> Rows = [];
        public readonly TextBlock Quota = Text("", 14, Subtle, false, 2);
        public readonly TextBlock Count = Text("", 13, Subtle);
        public readonly TextBox Search = new() { PlaceholderText = "搜索标题、UP 主或 BV 号", MaxLength = 120 };
        public readonly ComboBox Status = new() { ItemsSource = new[] { "全部状态", "可播放", "进行中", "已暂停", "需处理" }, SelectedIndex = 0, Width = 114 };
        public readonly ComboBox Order = new() { ItemsSource = new[] { "最新添加", "文件最大", "标题排序" }, SelectedIndex = 0, Width = 114 };
        public readonly StackPanel Jobs = Stack(15);
        public readonly StackPanel Filters = Stack(10);
        public readonly Button Pause = Btn("Pause", "暂停全部", bg: Soft);
        public readonly Button Resume = Btn("Play", "继续全部", bg: Soft);
        public readonly TextBlock Empty = Text("没有符合条件的缓存", 14, Subtle);
        public List<DownloadJob> Matches = [];
        public int Limit = 20;
        public Button? More;
        public bool ShowingSample;
    }
    CachePanel? cachePanel;
    int cacheRefreshPending;
    bool importing;

    async Task PickImports()
    {
        if (importing || closing || modal) return;
        importing = true;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary, ViewMode = PickerViewMode.Thumbnail };
            InitializeWithWindow.Initialize(picker, Handle);
            picker.FileTypeFilter.Add(".mp4");
            var picked = await picker.PickMultipleFilesAsync();
            if (picked.Count > 0)
                await ConfirmImports(picked.Select(file => file.Path).ToArray());
        }
        finally { importing = false; }
    }

    async Task ConfirmImports(string[] paths)
    {
        var plan = await Task.Run(() => cache.PreviewImport(paths));
        if (closing || modal || route != PageId.Cache) return;
        var entries = Stack(6);
        foreach (var file in plan.Files)
            entries.Children.Add(Text(Path.GetFileName(file.Path) + "  ·  " + Display.Bytes(file.Bytes), 13, Body, false, 2));
        foreach (var reason in plan.Skipped)
            entries.Children.Add(Text("跳过  " + reason, 13, Subtle, false, 2));
        var view = Scroll(entries);
        view.MaxHeight = 205;
        var confirm = new CheckBox { Content = "我有权在本机离线保存这些文件" };
        var body = Stack(12, false, Text($"可导入 {plan.Files.Count} 个  ·  {Display.Bytes(plan.Bytes)}    跳过 {plan.Skipped.Count} 个", 15, Body, true), view);
        if (!plan.CanImport)
        {
            body.Children.Add(Text(plan.Error, 14, Danger, false, 3));
            await Dialog("批量导入", body, close: "关闭");
            return;
        }
        body.Children.Add(confirm);
        var result = Dialog("批量导入", body, "开始缓存");
        if (currentDialog is { } dialog)
        {
            dialog.IsPrimaryButtonEnabled = false;
            confirm.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
            confirm.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
        }
        if (await result != ContentDialogResult.Primary || confirm.IsChecked != true || closing) return;
        int count = await Task.Run(() => cache.Import(plan, true));
        if (closing) return;
        Toast(count > 0 ? $"已添加 {count} 个缓存任务" : "文件、队列或容量已变化，请重新选择");
        if (route == PageId.Cache) RenderCache();
    }

    async Task CacheSettings()
    {
        var quota = new NumberBox { Minimum = 1, Maximum = 500, Value = prefs.QuotaGiB, SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var limit = new ComboBox { ItemsSource = new[] { "不限速", "1 MB/s", "2 MB/s", "5 MB/s", "10 MB/s" }, HorizontalAlignment = Horizontal.Stretch };
        int[] rates = [0, 1, 2, 5, 10];
        limit.SelectedIndex = Math.Max(Array.IndexOf(rates, prefs.LimitMiBs), 0);
        var content = Stack(11, false, Text("最大容量（GB）", 14, Body, true), quota, Text("缓存限速", 14, Body, true), limit,
            Text("已完成的缓存只由你手动删除。调整容量不会自动清理文件。", 13, Subtle, false, 3), Text("视频目录", 14, Body, true),
            Text(db.VideoRoot, 13, Subtle, false, 3));
        if (await Dialog("缓存设置", content, "保存") != ContentDialogResult.Primary)
            return;
        int capacity = double.IsFinite(quota.Value) ? (int)Math.Round(quota.Value) : prefs.QuotaGiB;
        SetPreference(prefs with
        {
            QuotaGiB = Math.Clamp(capacity, 1, 500),
            LimitMiBs = rates[Math.Max(0, limit.SelectedIndex)]
        });
        if (route == PageId.Settings)
            RenderSettings();
        else if (route == PageId.Cache)
            RenderCache();
    }
    string SamplePath => Path.Combine(AppContext.BaseDirectory, "Assets", "Morning.mp4");
    async Task AddDownload(Item? item = null)
    {
        if (item?.IsLive == true)
        {
            Toast("直播不能离线缓存");
            return;
        }
        if (item != null && cache.Find(item) != null)
        {
            Toast("这一集已经缓存，可在离线缓存中播放");
            return;
        }
        bool web = item?.Kind == MediaKind.Video;
        var path = new TextBox { Text = item?.SourceFile ?? "", PlaceholderText = "本机 MP4 路径或获准下载的 HTTPS 文件地址", MaxLength = 3000 };
        var choose = Plain("FolderOpen", "选择文件", () => Safe(async () => { var f = await FilePicker(true); if (f != null) path.Text = f; }));
        var panel = Stack(13);
        if (item != null)
            panel.Children.Add(Text(item.Title, 17, Body, true, 2));
        if (web)
        {
            panel.Children.Add(Text("B 站播放器仅提供在线播放。如已有该视频的授权 MP4，可在此关联，之后按分 P 离线播放。", 14, Subtle, false, 0));
            if (item!.Parts.Length > 1)
                panel.Children.Add(Text($"第 {item.Page} P    ·    {item.Parts.FirstOrDefault(x => x.Number == item.Page)?.Title}", 13, Accent, true, 2));
        }
        else
            panel.Children.Add(Text("把自有或获准离线使用的 MP4 加入本机资料库。文件按原画质保存。", 14, Subtle, false, 3));
        panel.Children.Add(Split(path, choose, 6));
        var title = new TextBox { MaxLength = 120, PlaceholderText = "自定义标题（可选）" };
        if (item == null)
            panel.Children.Add(title);
        var check = new CheckBox { Content = "我拥有该文件，或已获得离线使用许可。" };
        var detail = Text("仅保存完整文件。临时网络地址不写入数据库。", 13, Subtle, false, 2);
        panel.Children.Add(detail);
        panel.Children.Add(check);
        void SizeHint()
        {
            try
            {
                string value = path.Text.Trim();
                if (!value.StartsWith(@"\\") && !value.StartsWith("//") && Path.IsPathFullyQualified(value) && File.Exists(value))
                    detail.Text = $"{Display.Bytes(new FileInfo(value).Length)}    ·    可用磁盘 {Display.Bytes(new DriveInfo(Path.GetPathRoot(db.VideoRoot)!).AvailableFreeSpace)}";
                else
                    detail.Text = "网络文件在开始传输前检查配额与磁盘空间。临时地址只保留在内存。";
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { detail.Text = "请检查文件路径。"; }
        }
        path.TextChanged += (_, _) => SizeHint();
        SizeHint();
        for (; ; )
        {
            var result = await Dialog("缓存视频", panel, "加入队列");
            if (result != ContentDialogResult.Primary)
                return;
            if (check.IsChecked != true || string.IsNullOrWhiteSpace(path.Text))
            {
                detail.Text = "请提供视频文件，并确认离线使用许可。";
                detail.Foreground = Danger;
                continue;
            }
            try
            {
                string input = path.Text.Trim().Trim('"');
                var media = item;
                if (media == null)
                {
                    if (Path.IsPathFullyQualified(input))
                        media = Item.Local(input);
                    else
                    {
                        var url = CacheQueue.VerifiedUrl(input);
                        var label = Path.GetFileNameWithoutExtension(url.AbsolutePath);
                        media = new Item { Id = Address.Hash(url.GetLeftPart(UriPartial.Path))[..24], Kind = MediaKind.File, Title = string.IsNullOrWhiteSpace(label) ? "授权视频" : Uri.UnescapeDataString(label), Author = "授权文件" };
                    }
                    if (!string.IsNullOrWhiteSpace(title.Text))
                        media = media with
                        {
                            Title = title.Text.Trim()
                        };
                }
                cache.Add(media, input, true);
                Toast("已加入离线缓存，可在侧栏查看进度");
                if (route == PageId.Cache && !OnWatch)
                    RenderCache();
                return;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidDataException or InvalidOperationException)
            {
                detail.Text = Reason(ex);
                detail.Foreground = Danger;
            }
        }
    }
    void OnCacheChanged(DownloadJob changed)
    {
        if (closing)
            return;
        if (Interlocked.Exchange(ref cacheRefreshPending, 1) == 0)
            DispatcherQueue.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref cacheRefreshPending, 0);
                if (!closing && route == PageId.Cache && cachePanel != null)
                    RefreshCache(cachePanel);
            });
        if (changed.State is not (JobState.Completed or JobState.Failed)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closing) return;
            if (changed.State == JobState.Completed)
                Toast("缓存完成 · " + changed.Media.Title);
            if (changed.State == JobState.Failed)
                Toast(changed.Note);
        });
    }
    string JobText(DownloadJob j)
    {
        var label = j.Media.Page > 1 ? $"P{j.Media.Page}  ·  " : "";
        var size = j.Total > 0 ? $"{Display.Bytes(j.Received)} / {Display.Bytes(j.Total)}" : "准备文件";
        if (j.Complete)
            size = Display.Bytes(j.Total);
        return label + j.Status + (j.State == JobState.Downloading ? $" {j.Percent:0}%" : "") + "    ·    " + size + (string.IsNullOrWhiteSpace(j.Note) ? "" : "    ·    " + j.Note);
    }
    void RenderCache()
    {
        if (route != PageId.Cache || closing) return;
        if (cachePanel != null)
        {
            RefreshCache(cachePanel);
            return;
        }
        var panel = cachePanel = new CachePanel();
        var titleBar = Stack(6, true, Btn("SlidersHorizontal", null, () => Safe(CacheSettings), Subtle, tip: "缓存设置"),
            Plain("FolderOpen", "批量导入", () => Safe(PickImports)), Primary("Plus", "添加缓存", () => Safe(() => AddDownload())));
        var rows = BeginPage("离线缓存", titleBar);
        rows.Children.Add(Split(panel.Quota, Btn("FolderOpen", "打开本机视频", () => Safe(PickLocalAsync), Accent)));
        rows.Children.Add(panel.Filters);
        rows.Children.Add(panel.Jobs);
        panel.More = Plain("ChevronDown", "显示更多", () => { panel.Limit += 20; RefreshCache(panel); });
        rows.Children.Add(panel.More);
        AutomationProperties.SetName(panel.Search, "搜索缓存");
        AutomationProperties.SetName(panel.Status, "缓存状态");
        AutomationProperties.SetName(panel.Order, "缓存排序");
        panel.Filters.Children.Add(Split(panel.Search, Stack(8, true, panel.Status, panel.Order)));
        panel.Filters.Children.Add(Split(panel.Count, Stack(8, true, panel.Pause, panel.Resume)));
        void Filter()
        {
            panel.Limit = 20;
            RefreshCache(panel);
        }
        panel.Search.TextChanged += (_, _) => Filter();
        panel.Status.SelectionChanged += (_, _) => Filter();
        panel.Order.SelectionChanged += (_, _) => Filter();
        Help(panel.Pause, "暂停所有符合筛选条件的任务");
        Help(panel.Resume, "继续所有符合筛选条件的暂停任务");
        panel.Pause.Click += (_, _) => Safe(() => ChangeMatching(panel, false));
        panel.Resume.Click += (_, _) => Safe(() => ChangeMatching(panel, true));
        RefreshCache(panel);
    }

    async Task ChangeMatching(CachePanel panel, bool resume)
    {
        var ids = panel.Matches.Where(j => resume ? j.State == JobState.Paused :
            j.State is JobState.Downloading or JobState.Queued).Select(j => j.Id).ToArray();
        if (resume)
        {
            int started = await Task.Run(() => cache.ResumeMany(ids));
            if (started < ids.Length) Toast($"已继续 {started} 个，其他任务请单独检查来源或授权");
        }
        else await Task.Run(() => cache.PauseManyAsync(ids));
        RefreshCache(panel);
    }

    void RefreshCache(CachePanel panel)
    {
        if (panel != cachePanel || closing) return;
        var list = cache.Snapshot;
        long used = list.Sum(x => x.Received);
        panel.Quota.Text = $"已用 {Display.Bytes(used)}  /  {prefs.QuotaGiB} GB    ·    " + (prefs.LimitMiBs > 0 ? $"限速 {prefs.LimitMiBs} MB/s" : "不限速");
        panel.Filters.Visible(list.Count > 0);
        var rows = panel.Jobs;
        if (list.Count == 0)
        {
            if (panel.ShowingSample) return;
            rows.Children.Clear();
            panel.Rows.Clear();
            panel.More!.Visible(false);
            panel.ShowingSample = true;
            var example = Item.Local(SamplePath, "晨湖 · 无声短片");
            var art = Thumbnail(example);
            var bitmap = new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/Morning.jpg")), Stretch = Stretch.UniformToFill };
            art.Add(bitmap);
            art.Width = AvailableWidth > 740 ? 220 : 130;
            art.Height = Math.Round(art.Width * 9 / 16);
            art.VerticalAlignment = Vertical.Center;
            var feature = Matrix("a *", "a");
            var copy = Stack(9, false, Text("试试离线播放", 17, Body, true), Text("用随附的 20 秒原创短片体验缓存，或添加自己的 MP4。", 14, Subtle, false, 3),
                Stack(7, true, Primary("Download", "缓存短片", () =>
                {
                    cache.Add(example, SamplePath, true);
                    RenderCache();
                }), Btn("Play", "先播放", () => OpenItem(example), Accent, null)));
            feature.ColumnSpacing = 18;
            feature.Add(art);
            feature.Add(copy, 1);
            rows.Children.Add(PanelOf(feature, Side, 14, new Thickness(17)));
            rows.Children.Add(Text("只处理本机或已获离线授权的文件。不会下载直播或自动解析 B 站视频流。", 13, Subtle, false, 3));
            return;
        }
        if (panel.ShowingSample)
        {
            panel.ShowingSample = false;
            rows.Children.Clear();
        }
        var matches = panel.Matches = CacheLibrary.Select(list, (CacheStatus)Math.Max(0, panel.Status.SelectedIndex),
            panel.Search.Text, (CacheOrder)Math.Max(0, panel.Order.SelectedIndex));
        panel.Count.Text = $"筛选结果  {matches.Count} / {list.Count}";
        panel.Pause.IsEnabled = matches.Any(j => j.State is JobState.Downloading or JobState.Queued);
        panel.Resume.IsEnabled = matches.Any(j => j.State == JobState.Paused && !j.Expired);
        panel.More!.Visible(matches.Count > panel.Limit);
        var visible = matches.Take(panel.Limit).ToArray();
        var ids = visible.Select(j => j.Id).ToHashSet();
        foreach (var key in panel.Rows.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            rows.Children.Remove(panel.Rows[key].View);
            panel.Rows.Remove(key);
        }
        if (visible.Length == 0)
        {
            if (rows.Children.Count == 0) rows.Children.Add(panel.Empty);
            return;
        }
        rows.Children.Remove(panel.Empty);
        for (int i = 0; i < visible.Length; i++)
        {
            var j = visible[i];
            if (!panel.Rows.TryGetValue(j.Id, out var entry) || entry.State != j.State || entry.Expired != j.Expired)
            {
                if (entry != null) rows.Children.Remove(entry.View);
                panel.Rows[j.Id] = entry = CacheRow(j);
            }
            else
            {
                entry.Bar.Value = j.Percent;
                entry.Label.Text = JobText(j);
            }
            if (rows.Children.Count > i && rows.Children[i] == entry.View) continue;
            rows.Children.Remove(entry.View);
            rows.Children.Insert(i, entry.View);
        }
    }

    JobRow CacheRow(DownloadJob j)
    {
        var row = Matrix("a * a", "a");
        row.ColumnSpacing = 16;
        var art = Thumbnail(j.Media, 320, true);
        if (j.Media.SourceFile == SamplePath)
            art.Add(new Image { Source = new BitmapImage(new Uri("ms-appx:///Assets/Morning.jpg")), Stretch = Stretch.UniformToFill });
        void ResizeCover(double width)
        {
            art.Width = width > 660 ? 156 : 98;
            art.Height = Math.Round(art.Width * 9 / 16);
        }
        ResizeCover(AvailableWidth - 64);
        row.SizeChanged += (_, e) => ResizeCover(e.NewSize.Width);
        art.VerticalAlignment = Vertical.Center;
        row.Add(art);
        var name = Text(j.Media.Title, 16, Body, true, 2);
        var label = Text(JobText(j), 13, j.State is JobState.Failed or JobState.Missing ? Danger : Subtle, false, 2);
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = j.Percent, Height = 4, Foreground = Accent, Background = Line };
        bar.Visible(!j.Complete);
        var details = Stack(7, false, name, label, bar);
        details.VerticalAlignment = Vertical.Center;
        row.Add(details, 1);
        var ops = Stack(6, true);
        ops.VerticalAlignment = Vertical.Center;
        if (j.Complete)
        {
            BindPlayerIntent(row, j.Media);
            ops.Children.Add(Plain("Play", "播放", () => OpenItem(j.Media)));
        }
        else if (j.State is JobState.Downloading or JobState.Queued)
            ops.Children.Add(Plain("Pause", "暂停", () => Safe(() => cache.PauseAsync(j.Id))));
        else if (j.State != JobState.Verifying && !j.Expired)
            ops.Children.Add(Plain("RotateCw", j.State == JobState.Paused ? "继续" : "重试", () => Safe(async () =>
            {
                if (cache.NeedsSource(j))
                {
                    var input = new TextBox { PlaceholderText = "重新输入对应的授权文件地址" };
                    if (await Dialog("继续缓存", Stack(12, false, Text("文件版本无法确认时会从头下载。", 14, Subtle, false, 2), input), "继续") != ContentDialogResult.Primary)
                        return;
                    cache.Resume(j.Id, input.Text);
                }
                else if (!string.IsNullOrEmpty(j.InputPath) && !File.Exists(j.InputPath))
                    await AddDownload(j.Media);
                else
                    cache.Resume(j.Id);
            })));
        ops.Children.Add(Btn("Trash2", null, () => Safe(async () =>
        {
            if (!await Ask("移除缓存？", "只移除缓存副本和排队记录。原文件和已保存的封面不受影响。", "移除"))
                return;
            if (now?.PartKey == j.Media.PartKey)
                EndPlayback();
            await cache.DeleteAsync(j.Id);
            RenderCache();
        }), Subtle, null, "移除缓存"));
        row.Add(ops, 2);
        return new(Stack(15, false, row, Rule()), bar, label, j.State, j.Expired);
    }
}
