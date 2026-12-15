using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    bool holdActive, mousePressed, spacePressed, sessionComments;
    double HoldRate => Math.Max(prefs.HoldRate, prefs.Speed);

    void StartMouseHold()
    {
        if (holdActive || spacePressed || !prefs.MouseHold || now?.IsLive != false || PlaybackPaused ||
            !shownStream || closing || modal || siteControls || web?.PromptVisible == true) return;
        mousePressed = holdActive = true;
        Safe(() => ApplyRate(HoldRate, true));
    }
    void StopMouseHold()
    {
        if (mousePressed) CancelSpace();
    }
    void BindNativeHold(PictureTaps taps)
    {
        var surface = taps.Surface;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
        Windows.Foundation.Point start = default;
        uint? pointer = null;
        void Release()
        {
            wait.Stop();
            pointer = null;
            if (transport?.Taps == taps) StopMouseHold();
        }
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            if (pointer == null || !surface.IsLoaded || transport?.Taps != taps) return;
            StartMouseHold();
            taps.IgnoreTap = mousePressed;
        };
        surface.PointerPressed += (_, e) =>
        {
            taps.IgnoreTap = false;
            if (!prefs.MouseHold || Modified || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
                !e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed || PlaybackPaused || !surface.CapturePointer(e.Pointer)) return;
            pointer = e.Pointer.PointerId;
            start = e.GetCurrentPoint(surface).Position;
            wait.Start();
        };
        surface.PointerMoved += (_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            var at = e.GetCurrentPoint(surface).Position;
            if (Math.Abs(at.X - start.X) > 6 || Math.Abs(at.Y - start.Y) > 6) Release();
        };
        surface.PointerReleased += (_, e) => { Release(); surface.ReleasePointerCapture(e.Pointer); };
        surface.PointerCaptureLost += (_, _) => Release();
        surface.PointerCanceled += (_, _) => Release();
        surface.Unloaded += (_, _) => Release();
    }
    int pressVersion;
    Button? siteAction;

    void PictureGesture(double ratio)
    {
        if (modal || now == null || !shownStream)
            return;
        var delta = PlaybackPolicy.DoubleTap(ratio, prefs.EdgeSeek && !now.IsLive);
        if (delta == 0)
            ToggleFullScreen();
        else
            SeekVideo((web?.Position ?? media?.PlaybackSession.Position.TotalSeconds ?? 0) + delta);
    }

    void BeginSpace()
    {
        if (mousePressed || spacePressed || closing || modal || web?.PromptVisible == true || !shownStream || now == null)
            return;
        if (now.IsLive || !prefs.HoldSpeed)
        {
            HandleFileKey(VirtualKey.Space);
            return;
        }
        spacePressed = true;
        int serial = ++pressVersion;
        Safe(async () =>
        {
            await Task.Delay(380);
            if (serial != pressVersion || !spacePressed || modal || !shownStream || closing || PlaybackPaused)
                return;
            holdActive = true;
            await ApplyRate(HoldRate, true);
        });
    }
    void EndSpace()
    {
        if (!spacePressed)
            return;
        bool tap = !holdActive;
        CancelSpace();
        if (tap && !closing && !modal && shownStream)
            HandleFileKey(VirtualKey.Space);
    }
    void CancelSpace()
    {
        pressVersion++;
        spacePressed = mousePressed = false;
        if (!holdActive)
            return;
        holdActive = false;
        if (!closing && shownStream)
            Safe(() => ApplyRate(prefs.Speed, true));
    }
    void DrawRate()
    {
        if (deck == null)
            return;
        double rate = holdActive ? HoldRate : prefs.Speed;
        string label = $"{rate:0.##}×";
        deck.Rate.Content = Text(label, 13, holdActive ? VideoAccent : White, true);
        Help(deck.Rate, $"播放速度 · {label}  {KeyFor(VirtualKey.U)} / {KeyFor(VirtualKey.I)}");
        if (holdActive)
            deck.ShowMessage($"快进 {label}");
        else
            deck.ShowMessage("");
    }
    async Task ApplyRate(double rate, bool temporary = false)
    {
        if (!PlaybackPolicy.ValidSpeed(rate) || !shownStream || now?.IsLive != false)
            return;
        int seq = generation;
        bool applied = web != null ? await web.SetSpeedAsync(rate, temporary) : transport?.SetSpeed(rate) == true;
        if (seq != generation || closing)
            return;
        if (!applied)
        {
            Toast("当前视频暂不支持这一倍速");
            return;
        }
        if (!temporary)
        {
            prefs = prefs with
            {
                Speed = rate
            };
            db.Save(prefs);
        }
        DrawRate();
        if (!temporary) deck?.Flash($"速度 {rate:0.##}×");
        ShowScreenControls();
    }

    void DrawComments()
    {
        if (deck == null)
            return;
        bool on = sessionComments && (now?.IsLive != true || !minimal && !miniMode);
        deck.Danmaku.Content = Text("弹幕", 13, on ? VideoAccent : White, true);
        deck.Danmaku.Background = on ? Paint("FFFFFF", 20) : Clear;
        Help(deck.Danmaku, (on ? "关闭弹幕  " : "开启弹幕  ") + KeyFor(VirtualKey.D));
    }
    async Task ToggleComments()
    {
        if (nativeStream != null && now != null)
        {
            sessionComments = !sessionComments;
            if (prefs.Performance != PerformanceMode.Economy)
                SetPreference(prefs with { VideoDanmaku = sessionComments });
            if (sessionComments) StartNativeComments();
            else StopNativeComments();
            DrawComments();
            return;
        }
        if (web is not { } host || now == null)
            return;
        if (now.IsLive && (minimal || miniMode))
        {
            Toast("返回常规直播后可打开弹幕");
            return;
        }
        bool on = !sessionComments;
        bool success = await host.SetCommentsAsync(on);
        if (host != web || now == null)
            return;
        if (!success)
        {
            Toast("站内弹幕开关暂不可用");
            return;
        }
        sessionComments = on;
        if (prefs.Performance != PerformanceMode.Economy)
        {
            prefs = now.IsLive ? prefs with
            {
                LiveDanmaku = on
            } : prefs with
            {
                VideoDanmaku = on
            };
            db.Save(prefs);
        }
        DrawComments();
    }

    async Task ShowNativeSiteControls(bool show)
    {
        if (web is not { } host)
            return;
        siteControls = show;
        if (show)
            ConcealBar();
        await host.SetBarAsync(!show);
        if (host != web || closing)
            return;
        RefreshSiteButton();
        if (show)
            Toast("已切换到站内控件 · 按 B 返回桌面控制栏");
        else
            ShowScreenControls();
    }
    void RefreshSiteButton()
    {
        if (siteAction == null)
            return;
        siteAction.Visible(siteControls && web != null);
        if (siteControls)
            Help(siteAction, "返回桌面控制栏  B");
    }
    void PlaybackMenu(Button anchor, bool speeds)
    {
        if (deck is not { } bar || now == null || !anchor.IsLoaded)
            return;
        var fly = new MenuFlyout { ShouldConstrainToRootBounds = false, Placement = FlyoutPlacementMode.Top };
        void Entry(string title, Action action)
        {
            var choice = new MenuFlyoutItem { Text = title };
            choice.Click += (_, _) => { if (bar == deck) action(); };
            fly.Items.Add(choice);
        }
        if (speeds)
        {
            foreach (var rate in PlaybackRates)
                Entry((prefs.Speed == rate ? "✓  " : "    ") + $"{rate:0.##}×", () => Safe(() => ApplyRate(rate)));
        }
        else
        {
            if (miniMode && mini is { FullScreen: false } floating) AddMiniMenu(fly, floating);
            if (!now.IsLive)
            {
                Entry("从头播放", () => SeekVideo(0));
                if (timeline?.Chapters is { Length: > 0 } chapters)
                {
                    var menu = new MenuFlyoutSubItem { Text = "视频章节" };
                    foreach (var chapter in chapters)
                    {
                        var mark = new MenuFlyoutItem { Text = Display.Duration(chapter.Seconds) + "   " + ClipText(chapter.Title, 24) };
                        mark.Click += (_, _) => { if (deck == bar) SeekVideo(chapter.Seconds); };
                        menu.Items.Add(mark);
                    }
                    fly.Items.Add(menu);
                }
                if (now.AuthorId > 0) Entry("UP 主主页", () => { if (now != null) AuthorPage(now); });
                if (laterSource?.Group != null)
                    Entry(prefs.AutoCollections ? "关闭合集和收藏夹连播" : "开启合集和收藏夹连播", () => SetPreference(prefs with { AutoCollections = !prefs.AutoCollections }));
                else if (laterSource != null)
                    Entry(prefs.AutoLater ? "关闭稍后再看连播" : "开启稍后再看连播", () => SetPreference(prefs with { AutoLater = !prefs.AutoLater }));
                if (Upcoming(true) != null && bar.Next.Visibility != Visibility.Visible)
                    Entry("播放下一条", () => AdvancePlayback(true));
                if (bar.Rate.Visibility != Visibility.Visible)
                    Entry("播放速度", () => DispatcherQueue.TryEnqueue(() => PlaybackMenu(anchor, true)));
                if (playQueue.Count > 0 && bar.Queue.Visibility != Visibility.Visible)
                    Entry($"播放队列 · {playQueue.Count} 条", () => Safe(ShowQueue));
                Entry(prefs.AutoParts ? "关闭分 P 连播" : "开启分 P 连播", () =>
                    SetPreference(prefs with
                    {
                        AutoParts = !prefs.AutoParts
                    }));
            }
            if (nativeStream != null)
            {
                if (nativeStream.Dash != null && bar.Quality.Visibility != Visibility.Visible)
                    Entry("选择清晰度", () => DispatcherQueue.TryEnqueue(() => Safe(() => ShowQualities(anchor))));
                if (bar.Danmaku.Visibility != Visibility.Visible)
                    Entry(sessionComments ? "关闭弹幕" : "开启弹幕", () => Safe(ToggleComments));
                if (!miniMode) Entry("发送弹幕", () => Safe(() => NativeAction(3)));
                Entry("切回官方播放", () => SwitchToOfficial());
            }
            if (web != null)
            {
                if (bar.Quality.Visibility != Visibility.Visible && (!now.IsLive || qualityText != ""))
                    Entry("选择清晰度", () => DispatcherQueue.TryEnqueue(() => Safe(() => ShowQualities(anchor))));
                if (bar.Danmaku.Visibility != Visibility.Visible)
                    Entry(sessionComments ? "关闭弹幕" : "开启弹幕", () => Safe(ToggleComments));
                Entry("重新加载并继续播放", () =>
                {
                    if (now != null && web is { PromptVisible: false })
                        OpenItem(now, RetryPosition(), keepWindow: true, forceWeb:true);
                });
                Entry("使用站内控件    B", () => Safe(() => ShowNativeSiteControls(true)));
            }
        }
        bar.Menu = fly;
        fly.Closed += (_, _) =>
        {
            if (bar.Menu == fly)
                bar.Menu = null;
            if (bar == deck && !siteControls)
                ShowScreenControls();
        };
        fly.ShowAt(anchor);
    }
}
