using Microsoft.UI.Xaml.Media.Animation;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    // Keep feed data and scroll position, not a hidden tree of decoded
    // thumbnails. Profile-only images must not be fetched again on return.
    bool suspendedFeed;
    DispatcherTimer? releaseCards;
    bool CanReleaseCards => !closing && OnWatch && !suspendedFeed && (memoryTight || prefs.Performance != PerformanceMode.Smooth) &&
        cards != null && !fetching && Browsing && !AccountMode && !List.Followed &&
        route is PageId.Home or PageId.Popular or PageId.Ranking or PageId.Live;

    void SuspendCards()
    {
        if (!CanReleaseCards || releaseCards != null)
            return;
        if (memoryTight || prefs.Performance == PerformanceMode.Economy)
        {
            ReleaseHiddenCards();
            return;
        }
        // A quick PiP round trip should not decode the entire visible grid
        // again. Only keep the old grid through a brief change of windows.
        releaseCards = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        releaseCards.Tick += ReleaseCardsTick;
        releaseCards.Start();
    }
    void CancelCardRelease()
    {
        if (releaseCards == null)
            return;
        releaseCards.Stop();
        releaseCards.Tick -= ReleaseCardsTick;
        releaseCards = null;
    }
    void ReleaseCardsTick(object? sender, object args)
    {
        if (sender is not DispatcherTimer timer || timer != releaseCards)
            return;
        CancelCardRelease();
        ReleaseHiddenCards();
    }
    void ReleaseHiddenCards()
    {
        if (!CanReleaseCards || cards == null)
            return;
        suspendedFeed = true;
        cards.ItemsSource = null;
        // During playback keep only the small recent set used by the sidebar.
        decodedCovers.Trim(DecodedBudget);
        // Discard dead thumbnail handles from long browsing sessions.
        foreach (var key in loadedCovers.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray())
            loadedCovers.Remove(key);
    }
    void RestoreCards()
    {
        CancelCardRelease();
        if (!suspendedFeed || closing)
            return;
        suspendedFeed = false;
        ApplyFeed(true);
    }

    void UpdateWebMemory()
    {
        if (web == null || closing)
            return;
        UpdateHiddenLive();
        var window = miniMode ? mini?.AppWindow : AppWindow;
        bool inactive = !miniMode && modal || window?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        web.SetInactive(inactive);
    }

    DispatcherTimer? refreshTimer;
    bool foreground, automaticRefresh;
    int FadeDuration => PlaybackPolicy.Fade(prefs, system.AnimationsEnabled);

    bool IsPublicFrontPage =>
        !closing && !memoryTight && foreground && now == null && !modal && loginWindow == null && libraryWindow == null &&
        prefs.Performance == PerformanceMode.Smooth && route is PageId.Home or PageId.Popular or PageId.Live &&
        AppWindow.IsVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized } &&
        !AccountMode && !List.Followed && !List.Filtered && List is { Loaded: true, Page: 1, Stale: false, Query: "", Notice: "" } &&
        search.Text.Length == 0 && search.FocusState == FocusState.Unfocused && feedScroll is { VerticalOffset: < 1, IsLoaded: true };
    bool MayRefreshFeed => !fetching && IsPublicFrontPage;
    void SetRefreshMode()
    {
        if (refreshTimer != null)
        {
            refreshTimer.Stop();
            refreshTimer.Tick -= RefreshTick;
            refreshTimer = null;
        }
        if (automaticRefresh)
            CancelBrowse();
        if (closing || prefs.Performance != PerformanceMode.Smooth)
            return;
        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        refreshTimer.Tick += RefreshTick;
        refreshTimer.Start();
    }
    void RefreshTick(object? sender, object args)
    {
        if (!MayRefreshFeed || recentTopics.TryGetValue((route, List.TopicIndex), out var prior) && prior.Until > Environment.TickCount64)
            return;
        LoadPage(false, false, automatic: true);
    }
    void ChangePerformance(int index)
    {
        if ((int)prefs.Performance == index)
            return;
        SetPreference(prefs with
        {
            Performance = (PerformanceMode)index
        });
        SetRefreshMode();
        if (miniMode)
        {
            AdjustMiniQuality();
            SyncComments();
        }
        RenderSettings();
    }
    void PerformanceSettings(StackPanel list)
    {
        list.Children.Add(Text("性能与播放", 18, Accent, true));
        string detail = prefs.Performance switch
        {
            PerformanceMode.Economy => "仅加载可见封面，关闭过渡、默认弹幕和播放器预热。离开播放页即释放播放器。",
            PerformanceMode.Smooth => "预载更多封面，悬停时快速预热，播放器通常保留 10 秒，连续换片时最多 30 秒。公开列表顶部每 5 分钟尝试刷新。",
            _ => "适量预载封面。悬停视频封面时预热，离开后通常保留 8 秒，连续换片时最多 22 秒，方便连续播放。"
        };
        list.Children.Add(Setting("性能模式", detail, Chips(["节能", "均衡", "流畅"], (int)prefs.Performance, ChangePerformance)));
        list.Children.Add(Setting("原生点播", "按账号权限播放，最高支持 1080P。不兼容时自动切换到官方播放器。关闭后下次点播使用官方播放器。",
            Toggle(prefs.NativeVod, "原生点播", on =>
            {
                SetPreference(prefs with { NativeVod = on });
                if (on) DropStandby();
            })));
        list.Children.Add(Setting("性能诊断", "查看本次运行的播放耗时、内存和缓存命中情况。仅在本机统计。", Plain("SlidersHorizontal", "查看", () => Safe(ShowPerformance))));
        list.Children.Add(Setting("极简模式节能", "直播进入极简时优先较低画质，离开时尝试恢复。", Toggle(prefs.MinimalEconomy, "极简模式节能",
            v => { SetPreference(prefs with { MinimalEconomy = v }); SyncComments(); })));
        static ComboBox Choice(string name, string[] labels, int index, Action<int> select)
        {
            var control = new ComboBox { ItemsSource = labels, SelectedIndex = index, MinWidth = 153, VerticalAlignment = Vertical.Center };
            AutomationProperties.SetName(control, name);
            control.SelectionChanged += (_, _) => { if (control.SelectedIndex >= 0) select(control.SelectedIndex); };
            return control;
        }
        List<(int Id, string Title)> quality = [
            (0, "自动"), (-1, "最高可用"), (120, "4K"), (116, "1080P 60帧"), (112, "1080P 高码率"),
            (80, "1080P"), (74, "720P 60帧"), (64, "720P"), (32, "480P"), (16, "360P")
        ];
        if (!quality.Any(q => q.Id == prefs.PreferredQuality))
            quality.Add((prefs.PreferredQuality, "上次选择"));
        list.Children.Add(Setting("默认清晰度", "按站内可选档位匹配。播放时手动切换会更新偏好。",
            Choice("默认清晰度", quality.Select(q => q.Title).ToArray(), quality.FindIndex(q => q.Id == prefs.PreferredQuality),
                i => SetPreference(prefs with { PreferredQuality = quality[i].Id }))));
        var rates = PlaybackRates;
        list.Children.Add(Setting("默认倍速", "对点播和本地视频生效，记住上一次选择。",
            Choice("默认倍速", rates.Select(r => $"{r:0.##}×").ToArray(), Array.IndexOf(rates, prefs.Speed),
                i => SetPreference(prefs with { Speed = rates[i] }))));
        list.Children.Add(Setting("自动续播", "从本机记录的分 P 位置继续。需要开启本机播放历史。", Toggle(prefs.ResumePlayback, "自动续播", v => SetPreference(prefs with { ResumePlayback = v }))));
        list.Children.Add(Setting("分 P 连播", "播完后自动播放下一 P，优先播放队列中的内容。", Toggle(prefs.AutoParts, "分 P 连播", v => SetPreference(prefs with { AutoParts = v }))));
        list.Children.Add(Setting("合集和收藏夹连播", "按合集或收藏夹中已加载的顺序连播。稍后再看的选片顺序优先。", Toggle(prefs.AutoCollections, "合集和收藏夹连播", v => SetPreference(prefs with { AutoCollections = v }))));
        list.Children.Add(Setting("稍后再看连播", "从稍后再看打开时，按当前列表顺序播放到末尾。队列和分 P 优先。", Toggle(prefs.AutoLater, "稍后再看连播", v => SetPreference(prefs with { AutoLater = v }))));
        list.Children.Add(Setting("提前准备下一条", "片尾最多提前 12 秒读取下一条的公开资料或校验离线缓存。节能模式和内存紧张时暂停。", Toggle(prefs.PrepareNext, "提前准备下一条", v => SetPreference(prefs with { PrepareNext = v }))));
        list.Children.Add(Setting("播放快捷键", "自定义 12 个按键和快进、快退时长。主窗口和桌面小窗共用。", Plain("SlidersHorizontal", "自定义", () => Safe(EditShortcuts))));
        list.Children.Add(Setting("长按画面加速", "按住鼠标左键临时加速，松开恢复。在线点播下次打开时生效。", Toggle(prefs.MouseHold, "长按画面加速", v => SetPreference(prefs with { MouseHold = v }))));
        double[] fast = [1.5, 2, 2.5, 3];
        list.Children.Add(Setting("长按倍速", "鼠标与空格共用。不会降低当前播放速度。", Choice("长按倍速", fast.Select(v => $"{v:0.#}×").ToArray(), Array.IndexOf(fast, prefs.HoldRate),
            i => SetPreference(prefs with { HoldRate = fast[i] }))));
        list.Children.Add(Setting("长按空格加速", "按住加速，松开恢复。轻按暂停或继续。", Toggle(prefs.HoldSpeed, "长按空格加速", v => SetPreference(prefs with { HoldSpeed = v }))));
        list.Children.Add(Setting("左右双击快进快退", "双击左侧回退 10 秒，右侧前进 10 秒，中间仍切换全屏。", Toggle(prefs.EdgeSeek, "左右双击快进快退", v => SetPreference(prefs with { EdgeSeek = v }))));
    }

    static readonly double[] PlaybackRates = [.5, .75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3];

    static void Fade(UIElement view, double from, double to, int duration, Action? finished = null)
    {
        var storyboard = new Storyboard();
        var opacity = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(duration) };
        Storyboard.SetTarget(opacity, view);
        Storyboard.SetTargetProperty(opacity, "Opacity");
        storyboard.Children.Add(opacity);
        if (finished != null)
            storyboard.Completed += (_, _) => finished();
        storyboard.Begin();
    }
}
