using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Diagnostics;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !Address.IsBili(u) || u.Scheme != "https")
            return;
        Safe(async () => { if (!await Launcher.LaunchUriAsync(u)) Toast("无法打开浏览器。"); });
    }
    async Task<ContentDialogResult> Dialog(string title, FrameworkElement content, string? confirm = null, string close = "取消", bool preferSave = false)
    {
        if (modal || closing)
            return ContentDialogResult.None;
        modal = true;
        ClosePoster();
        CancelSpace();
        ConcealBar();
        RefreshVideoBounds();
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = title,
            PrimaryButtonText = confirm ?? "",
            CloseButtonText = close,
            DefaultButton = preferSave ? ContentDialogButton.Primary : ContentDialogButton.Close,
            Content = content,
            RequestedTheme = Mode
        };
        dialog.Resources["AccentFillColorDefaultBrush"] = Accent;
        dialog.Resources["TextOnAccentFillColorPrimaryBrush"] = OnAccent;
        currentDialog = dialog;
        try
        {
            return await dialog.ShowAsync();
        }
        finally { dialog.Content = null; currentDialog = null; modal = false; RefreshVideoBounds(); ResumePendingAdvance(); }
    }
    async Task<bool> Ask(string title, string message, string confirm) => await Dialog(title, Text(message, 14, Body, false, 0), confirm) == ContentDialogResult.Primary;
    static string ClipText(string v, int max) => v.Length <= max ? v : v[..(char.IsHighSurrogate(v[max - 1]) ? max - 1 : max)] + "…";

    async Task<string?> FilePicker(bool mp4 = false)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary, ViewMode = PickerViewMode.Thumbnail };
        InitializeWithWindow.Initialize(picker, Handle);
        string[] types = mp4 ? [".mp4"] : [".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm"];
        foreach (string ext in types)
            picker.FileTypeFilter.Add(ext);
        var f = await picker.PickSingleFileAsync();
        return f?.Path;
    }
    async Task PickLocalAsync()
    {
        var file = await FilePicker();
        if (file != null)
            OpenLocal(file);
    }
    async Task SaveCover(Item item)
    {
        if (string.IsNullOrEmpty(item.Cover))
        {
            Toast("此来源没有可用的封面。");
            return;
        }
        Toast("正在获取封面…");
        var file = await covers.OriginalAsync(item.Cover, lifetime.Token);
        if (closing)
            return;
        using var stream = new InMemoryRandomAccessStream();
        using (var w = new DataWriter(stream))
        {
            w.WriteBytes(file.Bytes);
            await w.StoreAsync();
            w.DetachStream();
        }
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if ((ulong)decoder.PixelWidth * decoder.PixelHeight > 100000000)
            throw new InvalidDataException("图片像素过高，无法安全预览。");
        var bmp = await Decode(file.Bytes, 760);
        var preview = new Image { Source = bmp, Stretch = Stretch.Uniform, MaxHeight = 196, HorizontalAlignment = Horizontal.Center };
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "bili");
#if BILI_QA
        if (Environment.GetEnvironmentVariable("BILI_QA") != null)
            dir = Path.Combine(ResultDir, "Pictures");
#endif
        var location = Text(dir, 13, Subtle, false, 2);
        var choose = Plain("FolderOpen", "换目录", () => Safe(async () =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, Handle);
            if (await picker.PickSingleFolderAsync() is { } folder && !string.IsNullOrWhiteSpace(folder.Path))
                location.Text = dir = folder.Path;
        }));
        string suggested = Display.SafeName(item.Title) + "-" + item.Id;
        var name = new TextBox { Text = suggested, PlaceholderText = "文件名", MaxLength = 110 };
        var ext = file.Extension;
        var rows = Stack(12, false, PanelOf(preview, Soft, 9), Text($"{decoder.PixelWidth} × {decoder.PixelHeight}    ·    {ext[1..].ToUpperInvariant()}    ·    {Display.Bytes(file.Bytes.Length)}", 14, Body, true),
            Split(name, Text(ext, 14, Subtle)), Split(location, choose),
            Text("按来源提供的尺寸保存。请确认拥有保存权限，不覆盖已有文件。", 12, Subtle, false, 3));
        if (await Dialog("保存封面", rows, "保存") != ContentDialogResult.Primary)
            return;
        string final = await file.SaveUniqueAsync(dir, name.Text, lifetime.Token);
        Toast($"已保存到 {final}");
    }
    void AppearanceMenu(FrameworkElement anchor)
    {
        var fly = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Build()
        {
            var box = Stack(11);
            box.Width = 314;
            box.RequestedTheme = Mode;
            box.Children.Add(Text("外观", 18, Body, true));
            box.Children.Add(Chips(["跟随系统", "浅色", "深色"], (int)prefs.Brightness, i => { SetPreference(prefs with { Brightness = (Brightness)i }, true); Build(); }));
            box.Children.Add(PaletteBlock(() => Build()));
            box.Children.Add(Rule());
            box.Children.Add(Text("侧栏", 14, Body, true));
            box.Children.Add(Chips(["自动", "展开", "图标", "隐藏"], (int)prefs.Sidebar, i => { SetSidebar(i); Build(); }));
            fly.Content = box;
        }
        Build();
        fly.Closed += (_, _) => { if (route == PageId.Settings) RenderSettings(); };
        fly.ShowAt(anchor);
    }
    void SetSidebar(int value)
    {
        var mode = (SidebarMode)value;
        SetPreference(prefs with
        {
            Sidebar = mode,
            FoldTo = mode is SidebarMode.Compact or SidebarMode.Hidden ? mode : prefs.FoldTo
        });
    }
    StackPanel Chips(string[] labels, int selected, Action<int> choose)
    {
        var box = Stack(5, true);
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            bool active = i == selected;
            var b = Btn(null, labels[i], () => choose(index), active ? OnTab : Subtle, active ? Tab : Soft, size: 13, strong: active);
            b.Padding = Inset(11, 0);
            b.Height = 33;
            AutomationProperties.SetName(b, labels[i] + (active ? "，选中" : ""));
            box.Children.Add(b);
        }
        return box;
    }
    Grid PaletteBlock(Action updated)
    {
        var grid = Matrix("* *", "a a a a");
        grid.RowSpacing = 4;
        grid.ColumnSpacing = 10;
        for (int i = 0; i < Choices.Length; i++)
        {
            var option = Choices[i];
            var selected = prefs.Palette == option.Id;
            var dot = new Border { Width = 18, Height = 18, Background = Paint(Dark ? option.Night : option.Light), CornerRadius = new CornerRadius(9) };
            var row = Stack(9, true, dot, Text(option.Name, 14, Body, selected));
            if (selected)
                row.Children.Add(Icon("Check", Accent, 15));
            var b = Btn(null, option.Name, () => { SetPreference(prefs with { Palette = option.Id, AccentHex = "" }, true); updated(); }, Body, selected ? Mark : Clear);
            b.Content = row;
            b.HorizontalAlignment = Horizontal.Stretch;
            b.HorizontalContentAlignment = Horizontal.Left;
            b.Padding = Inset(9, 0);
            grid.Add(b, i % 2, i / 2);
        }
        return grid;
    }

    StackPanel BeginPage(string title, FrameworkElement? action = null)
    {
        var container = Matrix("*", "a *");
        container.Margin = new Thickness(28, 14, 27, 0);
        FrameworkElement heading = TitleText(title);
        if (action != null)
            heading = Split(heading, action);
        container.Add(heading);
        var rows = Stack(18);
        rows.Margin = new Thickness(0, 19, 9, 35);
        var viewer = Scroll(rows);
        container.Add(viewer, 0, 1);
        pageHost.Child = container;
        return rows;
    }
    static FrameworkElement Setting(string title, string sub, FrameworkElement control)
    {
        var text = Stack(4, false, Text(title, 15, Body, true), Text(sub, 13, Subtle, false, 3));
        text.VerticalAlignment = Vertical.Center;
        var row = Split(text, control, 22);
        row.MinHeight = 55;
        return row;
    }
    static ToggleSwitch Toggle(bool on, string name, Action<bool> action)
    {
        var toggle = new ToggleSwitch { IsOn = on, OffContent = "", OnContent = "", MinWidth = 50, Width = 54, HorizontalAlignment = Horizontal.Right, VerticalAlignment = Vertical.Center };
        toggle.Resources["ToggleSwitchFillOn"] = Accent;
        AutomationProperties.SetName(toggle, name);
        toggle.Toggled += (_, _) => action(toggle.IsOn);
        return toggle;
    }
    void RenderSettings()
    {
        double offset = ((pageHost.Child as Grid)?.Children.OfType<ScrollViewer>().FirstOrDefault()?.VerticalOffset) ?? 0;
        var list = BeginPage("设置", Btn("RotateCcw", "重置外观", () =>
        {
            SetPreference(prefs with
            {
                Palette = "mint", AccentHex = "", CardColumns = 0, CardSpace = 1,
                NavOrder = [], HiddenLinks = [], Glass = false, BlackPaper = false,
                Sidebar = SidebarMode.Auto,
                FoldTo = SidebarMode.Compact,
                Brightness = Brightness.Auto
            }, true);
            RenderNav();
            RenderSettings();
        }, Subtle));
        list.Children.Add(Text("账号", 18, Accent, true));
        list.Children.Add(AccountSettings());
        list.Children.Add(Rule());
        list.Children.Add(Text("外观", 18, Accent, true));
        var color = PaletteBlock(RenderSettings);
        color.Width = 320;
        color.HorizontalAlignment = Horizontal.Left;
        list.Children.Add(Setting("明暗模式", "使用系统外观，或单独设置 bili。", Chips(["跟随系统", "浅色", "深色"], (int)prefs.Brightness, i => { SetPreference(prefs with { Brightness = (Brightness)i }, true); RenderSettings(); })));
        list.Children.Add(color);
        list.Children.Add(Setting("侧栏", "按 Ctrl+B 切换。自动模式下随窗口宽度变化。", Chips(["自动", "展开", "图标", "隐藏"], (int)prefs.Sidebar, i => { SetSidebar(i); RenderSettings(); })));
        list.Children.Add(Rule());
        LayoutSettings(list);
        list.Children.Add(Rule());
        PerformanceSettings(list);
        list.Children.Add(Rule());
        list.Children.Add(Text("小窗与直播", 18, Accent, true));
        list.Children.Add(Setting("桌面小窗置顶", "按 P 切换小窗，按 T 切换置顶。小窗「更多」可调比例、透明度和鼠标穿透，按 Ctrl+Alt+Shift+P 恢复操作。", Toggle(prefs.Pin, "小窗置顶", v => SetPinned(v))));
        list.Children.Add(Setting("智能小窗", "播放中最小化主窗口时自动切到小窗，恢复时自动归位。手动打开的小窗保持独立。", Toggle(prefs.SmartMini, "智能小窗", v => SetPreference(prefs with { SmartMini = v }))));
        list.Children.Add(Setting("进度条缩略图", "悬停查看对应时刻。在线预览仅在有公开快照时可用。", Toggle(prefs.SeekPreview, "进度条缩略图", v => SetPreference(prefs with { SeekPreview = v }))));
        list.Children.Add(Setting("进房默认极简", "进入直播间时保留播放器，收起导航、房间资料和推荐。", Toggle(prefs.MinimalLive, "进房默认极简", v => SetPreference(prefs with { MinimalLive = v }))));
        list.Children.Add(Setting("后台直播节能", "播放窗口最小化 4 秒后尝试降低画质并关闭弹幕。可见小窗不受影响。", Toggle(prefs.BackgroundLive, "后台直播节能", v =>
        {
            SetPreference(prefs with { BackgroundLive = v });
            UpdateHiddenLive();
        })));
        list.Children.Add(Setting("直播弹幕", "在下一次进入常规直播时生效，取决于官方播放器。", Toggle(prefs.LiveDanmaku, "直播弹幕", v => SetPreference(prefs with { LiveDanmaku = v }))));
        list.Children.Add(Setting("视频弹幕", "作为下次打开 B 站视频的初始选项。", Toggle(prefs.VideoDanmaku, "视频弹幕", v => SetPreference(prefs with { VideoDanmaku = v }))));
        list.Children.Add(Setting("启动时静音", "下次播放时生效，声音仍可从播放器调节。", Toggle(prefs.Muted, "默认静音", v => SetPreference(prefs with { Muted = v }))));
        list.Children.Add(Setting("本地视频", "可拖入本机视频，也可按 Ctrl+O。", Plain("FolderOpen", "打开文件", () => Safe(PickLocalAsync))));
        list.Children.Add(Rule());
        list.Children.Add(Text("本机数据", 18, Accent, true));
        list.Children.Add(Setting("缓存空间与限速", $"上限 {prefs.QuotaGiB} GB    ·    " + (prefs.LimitMiBs > 0 ? $"{prefs.LimitMiBs} MB/s" : "不限速"), Plain("SlidersHorizontal", "缓存设置", () => Safe(CacheSettings))));
        list.Children.Add(Setting("原生点播同步账号历史", "登录后向 B 站同步播放进度。关闭后不再上报原生点播记录，官方播放仍由 B 站管理。",
            Toggle(prefs.SyncNativeHistory, "同步账号历史", v => SetPreference(prefs with { SyncNativeHistory = v }))));
        list.Children.Add(Setting("保存本机播放历史", "仅控制本机记录。登录后，站内观看记录由 B 站管理。", Toggle(prefs.StoreHistory, "保存历史", v => SetPreference(prefs with { StoreHistory = v }))));
        list.Children.Add(Setting("发现页显示继续观看", "显示最近未看完的本机记录。需要开启播放历史和自动续播。", Toggle(prefs.ShowContinue, "显示继续观看", v => SetPreference(prefs with { ShowContinue = v }))));
        list.Children.Add(Setting("记住播放队列", "在本机保存队列和本地文件路径，切换账号后仍可见。关闭会删除已保存的队列。", Toggle(prefs.RememberQueue, "记住播放队列", v => SetPreference(prefs with { RememberQueue = v }))));
        list.Children.Add(Setting("启动时先看本机资料库", "打开稍后再看，不请求热门或直播列表。", Toggle(prefs.StartLocal, "本机启动", v => SetPreference(prefs with { StartLocal = v }))));
        Maintenance(list);
        list.Children.Add(Rule());
        list.Children.Add(Text($"bili    ·    {typeof(App).Assembly.GetName().Version?.ToString(3)}    ·    Windows x64", 16, Body, true));
        list.Children.Add(Text("非官方桌面客户端。支持原生点播、官方登录和直播。公开列表可用性取决于平台。登录后可查看账号动态、直播关注、稍后再看和历史。本机记录独立保留。", 13, Subtle, false, 0));
        list.Children.Add(Text("Ctrl+K 搜索    ·    Ctrl+B 侧栏    ·    Q 播放队列    ·    B 站内控件    ·    空格 暂停/继续    ·    滚轮 音量    ·    双击或 F11 全屏    ·    Esc 退出全屏或返回", 13, Subtle, false, 3));
        var sv = (ScrollViewer)((Grid)pageHost.Child).Children[1];
        if (offset > 0)
            DispatcherQueue.TryEnqueue(() => sv.ChangeView(null, offset, null, true));
    }

}
