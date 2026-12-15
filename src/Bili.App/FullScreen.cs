using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    bool windowFull;
    bool IsPlayerFullScreen => miniMode ? mini?.FullScreen == true : windowFull;
    AppWindowPresenter? windowedPresenter;
    Popup? screenPopup;
    PlayerBar? deck;
    Grid? progressLine;
    ScaleTransform? lineProgress;
    bool siteControls;
    bool miniCompact => miniMode && !IsPlayerFullScreen;
    DispatcherTimer? screenIdle;
    PicturePointer? screenPointer;

    void ToggleFullScreen()
    {
        if (closing || modal || now == null || !shownStream && !IsPlayerFullScreen)
            return;
        SetFullScreen(!IsPlayerFullScreen);
    }

    void SetFullScreen(bool expand, bool render = true)
    {
        if (expand == IsPlayerFullScreen || closing && expand)
            return;
        if (!expand && embeddedFull)
        {
            embeddedFull = false;
            web?.Message("exit-fullscreen");
        }
        qualityFlyout?.Hide();
        deck?.Menu?.Hide();
        if (miniMode)
        {
            mini?.SetFullScreen(expand);
            AttachPlayerBar();
            AdjustMiniQuality();
            SyncComments();
            return;
        }
        try
        {
            if (expand)
            {
                windowedPresenter = AppWindow.Presenter;
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
            else if (windowedPresenter != null)
                AppWindow.SetPresenter(windowedPresenter);
            else
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            windowFull = expand;
            if (!expand)
            {
                windowedPresenter = null;
                DetachScreenControls();
            }
        }
        catch (Exception error)
        {
            App.Log(error);
            if (!closing)
                Toast("窗口暂时无法切换全屏");
            return;
        }
        if (render && !closing)
            RenderWatch();
        DispatcherQueue.TryEnqueue(RefreshVideoBounds);
    }

    void ExitScreenForClose()
    {
        if (IsPlayerFullScreen && !closing)
            SetFullScreen(false, false);
        DetachScreenControls();
        windowFull = false;
        windowedPresenter = null;
    }

    // A child HWND paints above WinUI. The popup has its own composition
    // surface, anchored within the active video bounds on either window.
    void AttachPlayerBar()
    {
        DetachScreenControls();
        var picture = miniMode ? mini?.Surface : screen;
        if (!shownStream || now == null || picture == null || closing)
            return;
        int seq = generation;
        int? revision = web?.MediaRevision;
        void SeekCurrent(double position)
        {
            if (generation == seq && revision == web?.MediaRevision)
                SeekVideo(position);
        }
        var bar = new PlayerBar(KeyFor, miniCompact, now.IsLive, web != null, IsPlayerFullScreen,
            now.IsLive ? minimal : theater, miniMode, SeekCurrent);
        deck = bar;
        timeline = bar.Timeline;
        if (timeline != null)
        {
            timeline.SetChapters(Chapter.Parse(now.Description, now.Duration));
            timeline.PreviewFrame = PreviewFrame;
            timeline.HideFrame = HideFrame;
        }
        if (!now.IsLive)
        {
            lineProgress = new ScaleTransform { ScaleX = 0 };
            progressLine = Matrix();
            progressLine.Background = Paint("243037");
            progressLine.Height = 2;
            progressLine.VerticalAlignment = Vertical.Bottom;
            progressLine.IsHitTestVisible = false;
            progressLine.Add(new Border { Background = VideoAccent, RenderTransform = lineProgress });
            picture.Add(progressLine);
        }
        screenPopup = new Popup
        {
            ShouldConstrainToRootBounds = false,
            IsLightDismissEnabled = false,
            Child = bar.Root
        };
        screenIdle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2450) };
        screenIdle.Tick += HideScreenControls;
        screenPointer = new PicturePointer(miniMode ? mini! : this, picture, RevealScreenControls);
        bar.Root.SizeChanged += (_, _) => { if (bar == deck) PositionScreenControls(); };
        bar.Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) =>
        {
            if (bar == deck && screenIdle != null)
            {
                screenIdle.Stop();
                screenIdle.Start();
            }
        }), true);
        bar.Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (bar != deck || e.Key != VirtualKey.F11 && (e.Key != VirtualKey.Escape || !IsPlayerFullScreen))
                return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown)
                ToggleFullScreen();
        }), true);
        ConnectPlayerBar(bar);
        if (offerRestart && timeline != null)
        {
            offerRestart = false;
            bar.OfferRestart(() => SeekCurrent(0));
        }
        if (web is { } host)
            _ = host.SetBarAsync(!siteControls);
        RefreshTimeline();
        // AppWindow.Show(false) does not synchronously connect the mini
        // window's XAML tree. Wait for its picture rather than storing a null root.
        void OnPictureLoaded(object sender, RoutedEventArgs args)
        {
            picture.Loaded -= OnPictureLoaded;
            if (bar == deck)
                ShowScreenControls();
        }
        if (!picture.IsLoaded)
            picture.Loaded += OnPictureLoaded;
        else
            DispatcherQueue.TryEnqueue(() => { if (deck == bar) ShowScreenControls(); });
    }

    void PositionScreenControls()
    {
        var picture = miniMode ? mini?.Surface : screen;
        var window = miniMode ? (Window?)mini : this;
        if (screenPopup?.Child is not FrameworkElement surface || window == null ||
            picture is not { IsLoaded: true, ActualWidth: > 80, ActualHeight: > 50 } ||
            picture.XamlRoot != screenPopup.XamlRoot)
            return;
        var origin = picture.TransformToVisual(window.Content).TransformPoint(default);
        double width = picture.ActualWidth, height = picture.ActualHeight;
        double margin = miniCompact ? 4 : IsPlayerFullScreen ? 32 : 12;
        double w = Math.Min(width - 2 * margin, IsPlayerFullScreen ? Math.Clamp(width * .70, 520, 1024) : 1140);
        surface.Width = Math.Max(1, w);
        double h = surface.ActualHeight > 0 ? surface.ActualHeight : miniCompact ? 52 : 69;
        screenPopup.HorizontalOffset = Math.Round(origin.X + (width - w) / 2);
        screenPopup.VerticalOffset = Math.Round(origin.Y + Math.Max(0, height - h - margin));
    }

    // Check for missed input only after hiding. Routed input or a trusted
    // web message takes over as soon as it reaches the app again.
    void UpdatePointerWatch()
    {
        if (screenPointer == null)
            return;
        var owner = miniMode ? mini?.AppWindow : AppWindow;
        if (closing || modal || mini?.PassThrough == true || siteControls || !shownStream || web is { Visible: false } or { PromptVisible: true } ||
            owner is not { IsVisible: true } || owner.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            screenPointer.Stop();
            return;
        }
        if (screenPopup?.IsOpen == false)
            screenPointer.Start();
    }
    void ShowScreenControls()
    {
        screenPointer?.Stop();
        RevealScreenControls();
    }
    void RevealScreenControls()
    {
        var picture = miniMode ? mini?.Surface : screen;
        var owner = miniMode ? mini?.AppWindow : AppWindow;
        if (closing || modal || mini?.PassThrough == true || siteControls || web?.PromptVisible == true || !shownStream || screenPopup == null || screenIdle == null ||
            picture is not { IsLoaded: true, ActualWidth: > 80 } ||
            owner?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            return;
        if (!screenPopup.IsOpen)
        {
            if (picture.XamlRoot is not { } ownerRoot)
                return;
            screenPopup.XamlRoot = ownerRoot;
            PositionScreenControls();
            screenPopup.IsOpen = true;
            if (web is { } current && timeline != null)
                _ = current.SetCompactClockAsync(false);
            RefreshSound();
            RefreshTimeline();
        }
        screenIdle.Stop();
        screenIdle.Start();
    }
    void HideScreenControls(object? sender, object args)
    {
        if (deck?.Engaged == true || qualityFlyout != null || holdActive)
            return;
        ConcealBar();
    }
    void ConcealBar()
    {
        screenIdle?.Stop();
        if (screenPopup?.IsOpen == true)
        {
            screenPopup.IsOpen = false;
            if (!closing && web is { } current && timeline != null)
                _ = current.SetCompactClockAsync(true);
        }
        timeline?.ClearPreview();
        deck?.ResetVolume();
        UpdatePointerWatch();
    }
    void DetachScreenControls()
    {
        CancelSpace();
        qualityFlyout?.Hide();
        deck?.ResetVolume();
        HideFrame();
        if (timeline != null)
        {
            timeline.PreviewFrame = null;
            timeline.HideFrame = null;
        }
        screenPointer?.Dispose();
        screenPointer = null;
        if (screenIdle != null)
        {
            screenIdle.Stop();
            screenIdle.Tick -= HideScreenControls;
            screenIdle = null;
        }
        if (screenPopup != null)
        {
            screenPopup.IsOpen = false;
            screenPopup.Child = null;
            screenPopup = null;
        }
        if (progressLine?.Parent is Panel p)
            p.Children.Remove(progressLine);
        progressLine = null;
        lineProgress = null;
        deck = null;
        timeline = null;
        playToggle = soundButton = qualityAction = null;
        webVolume = null;
    }
}

/// <summary>Keep native single taps distinct from an actual double tap.</summary>
internal sealed class PictureTaps
{
    readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly Action<double> doubleTap;
    public FrameworkElement Surface
    {
        get;
    }
    internal bool IgnoreTap;
    public PictureTaps(FrameworkElement surface, Action single, Action twice) : this(surface, single, _ => twice()) { }
    public PictureTaps(FrameworkElement surface, Action single, Action<double> twice)
    {
        Surface = surface;
        doubleTap = twice;
        surface.IsTapEnabled = surface.IsDoubleTapEnabled = true;
        delay.Tick += (_, _) => { delay.Stop(); if (surface.IsLoaded) single(); };
        surface.Unloaded += (_, _) => delay.Stop();
        surface.Tapped += (_, e) => { e.Handled = true; if (!IgnoreTap) Tap(); };
        surface.DoubleTapped += (_, e) => { e.Handled = true; DoubleTap(e.GetPosition(surface).X / Math.Max(1, surface.ActualWidth)); };
    }
    public void Tap()
    {
        delay.Stop();
        delay.Start();
    }
    public void DoubleTap(double ratio = .5)
    {
        delay.Stop();
        doubleTap(ratio);
    }
}
