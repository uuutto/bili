namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    internal BrowserContext? PlayerContext { get; private set; }
    internal void BeginLease(BrowserContext context)
    {
        PlayerContext = context;
        ProfileName = context.Profile;
    }
}

internal sealed partial class Shell
{
    readonly PlayerStandby standby = new();
    DispatcherTimer? hoverIntent;
    FrameworkElement? hoveredCover;
    Item? hoveredItem;

    long lastOnlineOpen, switchBurstUntil, lastPass;
    bool lowHeadroom;
    bool SwitchingOften => switchBurstUntil > Environment.TickCount64;
    TimeSpan PlayerRetention => TimeSpan.FromSeconds(memoryTight || prefs.Performance == PerformanceMode.Economy ? 0 :
        lowHeadroom ? 5 : prefs.Performance == PerformanceMode.Smooth ? (SwitchingOften ? 30 : 10) : (SwitchingOften ? 22 : 8));

    void TrackOnlineStart()
    {
        long nowMs = Environment.TickCount64;
        if (lastOnlineOpen != 0 && nowMs - lastOnlineOpen < 40_000)
            switchBurstUntil = nowMs + 45_000;
        lastOnlineOpen = nowMs;
    }
    bool CanReservePlayer => !memoryTight && !closing && !endingSession && !checkingAccount && loginWindow == null &&
        (!HasProfile || viewer != null && Environment.TickCount64 < nextAccountCheck) &&
        PlayerRetention > TimeSpan.Zero && (miniMode && mini?.AppWindow.IsVisible == true
            ? mini.AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized }
            : AppWindow.IsVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized });

    void BindVideoPress(FrameworkElement target, Item item)
    {
        if (item.Kind != MediaKind.Video) return;
        // Button handles PointerPressed before Click. A deliberate mouse press
        // can start a blank controller during the down/up interval.
        target.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
                e.GetCurrentPoint(target).Properties.IsLeftButtonPressed)
                ConsiderPlayer(target, item, pressed: true);
        }), true);
    }

    void BindPlayerIntent(FrameworkElement cover, Item item)
    {
        if (item.Kind is not (MediaKind.Video or MediaKind.File))
            return;
        BindVideoPress(cover, item);
        cover.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
                ConsiderPlayer(cover, item);
        };
        cover.PointerExited += (_, _) =>
        {
            if (hoveredCover == cover && hoverIntent?.IsEnabled == true)
                lastPass = Environment.TickCount64;
            CancelIntent(cover);
        };
        cover.Unloaded += (_, _) => CancelIntent(cover);
    }
    void ConsiderPlayer(FrameworkElement cover, Item item, bool pressed = false)
    {
        CancelIntent();
        if (!foreground || now != null || modal || !CanReservePlayer || item.Kind is not (MediaKind.Video or MediaKind.File))
            return;
        if (pressed)
        {
            if (!prefs.NativeVod && !lowHeadroom && !standby.Occupied && cover.IsLoaded &&
                item.Kind == MediaKind.Video && cache.Find(item) == null)
                standby.Preheat(PlaybackContext(), Handle, PlayerRetention);
            return;
        }
        hoveredCover = cover;
        hoveredItem = item;
        if (hoverIntent == null)
        {
            hoverIntent = new DispatcherTimer();
            hoverIntent.Tick += PrepareAfterHover;
        }
        bool fastPass = lastPass > 0 && Environment.TickCount64 - lastPass < 240;
        int delay = prefs.Performance == PerformanceMode.Smooth ? 160 : 350;
        if (fastPass || scrollingUntil > Environment.TickCount64 || lowHeadroom) delay += 160;
        else if (SwitchingOften) delay = Math.Max(140, delay - 100);
        hoverIntent.Interval = TimeSpan.FromMilliseconds(delay);
        hoverIntent.Start();
    }
    void PrepareAfterHover(object? sender, object args)
    {
        var cover = hoveredCover;
        var item = hoveredItem;
        CancelIntent();
        if (!foreground || now != null || modal || !CanReservePlayer || item == null || cover?.IsLoaded != true)
            return;
        if (scrollingUntil > Environment.TickCount64) return;
        if (cache.Find(item) is { } cached)
        {
            standby.Discard();
            cache.Prepare(cached);
            return;
        }
        cache.ForgetPrepared();
        if (prefs.NativeVod || item.Kind != MediaKind.Video) return;
        // Only create a blank, hidden controller. No video, history or account
        // validation request is sent until the user actually opens an item.
        standby.Preheat(PlaybackContext(), Handle, PlayerRetention);
    }
    void CancelIntent(FrameworkElement? cover = null)
    {
        if (cover != null && hoveredCover != cover)
            return;
        hoverIntent?.Stop();
        hoveredCover = null;
        hoveredItem = null;
    }
    void DropStandby()
    {
        switchBurstUntil = lastOnlineOpen = lastPass = 0;
        CancelNext();
        CancelIntent();
        cache.ForgetPrepared();
        standby.Discard();
    }
    void ReleaseWebPlayer(bool allowReuse)
    {
        var old = web;
        web = null;
        if (old == null)
            return;
        if (allowReuse && !prefs.NativeVod && CanReservePlayer && old.PlayerContext is { } context && context == PlaybackContext() &&
            old.TakeForReuse(Handle) is { } player)
        {
            standby.Park(context, player.Environment, player.Controller, PlayerRetention);
            return;
        }
        old.Dispose();
    }
}
