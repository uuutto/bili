using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using Windows.Media.Playback;

namespace Bili.Desktop;

internal sealed partial class MiniPlayer : Window
{
    [StructLayout(LayoutKind.Sequential)]
    struct CursorPoint
    {
        internal int X, Y;
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint cursor);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int WindowStyle(nint hwnd, int index);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, int command);
    readonly OverlappedPresenter presentation = OverlappedPresenter.Create();
    readonly Grid layout = Matrix("*", "a * a");
    readonly Grid toolbar = Matrix("a * a a a a");
    public Action? ReleaseSpace, LostFocus;
    public Func<bool>? Engaged;
    readonly Button pin = Btn("Pin", null, tip: "切换置顶  T");
    readonly Button size = Btn("Maximize", null, tip: "切换尺寸  S");
    readonly Button restore = Btn("Maximize2", null, tip: "还原  P");
    readonly Button close = Btn("X", null, tip: "停止并关闭小窗");
    readonly Border caption;
    readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromMilliseconds(270) };
    readonly Thumb grip;
    readonly TextBlock titleText;
    public readonly Grid Surface = Matrix();
    public Action? Restore, Finish, Reposition;
    public Action<bool>? Pinned;
    public Func<VirtualKey, bool, bool>? PlayerKey;
    public void RestoreHint(string key) => Help(restore, "还原  " + key);
    public Action? Save;
    bool goingAway, dragging, resizing;
    long changed;
    CursorPoint start, prior;
    PointInt32 origin;
    int originalW;
    double preset, height;
    long saveAfter;
    public bool PinOn => presentation.IsAlwaysOnTop;
    public nint Hwnd => WindowNative.GetWindowHandle(this);
    public bool IsTopmost => (WindowStyle(Hwnd, -20) & 8) != 0;
    public bool Independent => GetWindow(Hwnd, 4) == 0;
    public double Scale => Shell.GetDpiForWindow(Hwnd) / 96d;
    public double ChosenWidth => preset;
    public bool FullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    RectInt32 previousBounds;

    public void SwitchItem(Item item)
    {
        titleText.Text = item.Title;
    }

    void ControlsVisible(bool visible)
    {
        toolbar.Visible(visible);
        Reposition?.Invoke();
    }

    public void SetFullScreen(bool value)
    {
        if (FullScreen == value || goingAway)
            return;
        try
        {
            if (value)
            {
                if (PassThrough) SetPassThrough(false);
                previousBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                ControlsVisible(false);
            }
            else
            {
                AppWindow.SetPresenter(presentation);
                AppWindow.MoveAndResize(previousBounds);
                Wake();
            }
        }
        catch (Exception error) { App.Log(error); }
    }
    public bool BarVisible => toolbar.Visibility == Visibility.Visible;
    public string DisplayName => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).DisplayId.Value.ToString();
    RectInt32 Area => DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
    public MiniPlayer(Item item, Preferences prefs)
    {
        Title = "bili · 桌面小窗";
        BeginTools(prefs);
        RestoreHint(Shell.KeyName(PlaybackKeys.Binding(prefs.ShortcutKeys, 'P')));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "bili.ico"));
        presentation.SetBorderAndTitleBar(true, false);
        presentation.IsMaximizable = false;
        presentation.IsMinimizable = true;
        presentation.IsResizable = true;
        SetMinimumSize();
        presentation.IsAlwaysOnTop = prefs.Pin;
        AppWindow.SetPresenter(presentation);
        layout.RequestedTheme = ElementTheme.Dark;
        layout.Background = Black;
        Surface.Background = Black;
        toolbar.Background = Paint("101719");
        toolbar.Height = 34;
        toolbar.Padding = new Thickness(4, 0, 2, 0);
        toolbar.ColumnSpacing = 0;
        titleText = Text(item.Title, 12, White, true);
        titleText.Margin = new Thickness(7, 0, 0, 0);
        caption = PanelOf(titleText);
        caption.Background = Clear;
        Help(caption, "拖动标题移动 · 双击还原");
        foreach (var button in new[] { pin, size, restore, close })
        {
            button.Padding = Inset(5, 0);
            button.MinWidth = 28;
            button.Height = 28;
            button.CornerRadius = new CornerRadius(6);
        }
        size.Content = Icon("Maximize", White, 15);
        restore.Content = Icon("Maximize2", White, 15);
        close.Content = Icon("X", White, 17);
        pin.Click += (_, _) => Pinned?.Invoke(!PinOn);
        size.Click += (_, _) => CycleSize();
        restore.Click += (_, _) => Restore?.Invoke();
        close.Click += (_, _) => Finish?.Invoke();
        var handle = PanelOf(Icon("Expand", Paint("B6C2C6"), 13), Clear, 4, new Thickness(6, 0, 6, 0));
        grip = new Thumb { Height = 28, Width = 26, Opacity = 0, IsTabStop = false };
        var resizeBox = Matrix();
        resizeBox.Add(handle);
        resizeBox.Add(grip);
        Help(resizeBox, "拖动等比缩放 · 拖动窗口边缘可自由调整宽高");
        toolbar.Add(pin);
        toolbar.Add(caption, 1);
        toolbar.Add(size, 2);
        toolbar.Add(restore, 3);
        toolbar.Add(resizeBox, 4);
        toolbar.Add(close, 5);
        layout.Add(toolbar);
        layout.Add(Surface, 0, 1);
        Content = layout;
        caption.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(caption).Properties.IsLeftButtonPressed)
                return;
            StoreScreen();
            dragging = true;
            origin = AppWindow.Position;
            GetCursorPos(out start);
            caption.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        caption.PointerMoved += (_, e) =>
        {
            if (!dragging)
                return;
            GetCursorPos(out var cursor);
            AppWindow.Move(new PointInt32(origin.X + cursor.X - start.X, origin.Y + cursor.Y - start.Y));
        };
        caption.PointerReleased += (_, e) => { caption.ReleasePointerCapture(e.Pointer); Drop(); };
        caption.PointerCaptureLost += (_, _) => Drop();
        caption.DoubleTapped += (_, _) => Restore?.Invoke();
        grip.DragStarted += (_, _) => { resizing = true; originalW = AppWindow.Size.Width; origin = AppWindow.Position; GetCursorPos(out start); };
        grip.DragDelta += (_, _) =>
        {
            GetCursorPos(out var cursor);
            preset = Math.Clamp((originalW + cursor.X - start.X) / Scale, 224, Math.Max(224, Area.Width / Scale));
            height = preset * .5625;
            Place(Area, origin.X, origin.Y, false);
        };
        grip.DragCompleted += (_, _) => { resizing = false; Save?.Invoke(); };
        layout.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(Key), true);
        layout.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Space)
                ReleaseSpace?.Invoke();
        }), true);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
                LostFocus?.Invoke();
        };
        AppWindow.Closing += BeforeClose;
        AppWindow.Changed += WindowChanged;
        Surface.SizeChanged += (_, _) => Reposition?.Invoke();
        Surface.Loaded += (_, _) => Reposition?.Invoke();
        idle.Tick += CheckIdle;
        preset = prefs.MiniWidth;
        height = prefs.MiniHeight > 0 ? prefs.MiniHeight : preset * .5625;
        RenderPin();
    }
    void CheckIdle(object? sender, object args) => CheckPointer();
    void WindowChanged(AppWindow sender, AppWindowChangedEventArgs change)
    {
        if (goingAway)
            return;
        if (change.DidVisibilityChange || change.DidPresenterChange || change.DidSizeChange)
        {
            if (!sender.IsVisible || PassThrough || presentation.State == OverlappedPresenterState.Minimized) idle.Stop();
            else if (!idle.IsEnabled) idle.Start();
        }
        if (change.DidSizeChange)
        {
            RenderPin();
            if (sender.IsVisible && !FullScreen && presentation.State == OverlappedPresenterState.Restored)
            {
                ReadSize();
                saveAfter = Environment.TickCount64 + 400;
            }
        }
        Reposition?.Invoke();
    }
    void SetMinimumSize()
    {
        presentation.PreferredMinimumWidth = (int)Math.Ceiling(224 * Scale);
        presentation.PreferredMinimumHeight = (int)Math.Ceiling(126 * Scale);
    }
    void ReadSize()
    {
        var bounds = AppWindow.Size;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        preset = bounds.Width / Scale;
        height = bounds.Height / Scale;
    }
    void Drop()
    {
        if (!dragging)
            return;
        dragging = false;
        DropOnScreen();
        Save?.Invoke();
    }
    void BeforeClose(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (goingAway)
            return;
        e.Cancel = true;
        DispatcherQueue.TryEnqueue(() => Finish?.Invoke());
    }
    void Key(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled && e.Key is VirtualKey.Space or VirtualKey.F11 or VirtualKey.Escape ||
            FocusManager.GetFocusedElement(layout.XamlRoot) is Slider && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
            return;
        if (PlayerKey?.Invoke(e.Key, e.KeyStatus.WasKeyDown) == true) e.Handled = true;
    }
    (bool Pinned, bool Wide)? lastPin;
    void RenderPin()
    {
        var state = (PinOn, AppWindow.Size.Width / Scale >= 300);
        if (lastPin == state) return;
        lastPin = state;
        var mint = Paint("88F1D5");
        pin.Content = Label(PinOn ? "Pin" : "PinOff", state.Item2 ? (PinOn ? "已置顶" : "置顶") : null, PinOn ? mint : White, 11, true, 14, state.PinOn);
        pin.Background = PinOn ? Paint("153F39") : Clear;
        Help(pin, PinOn ? "取消置顶  T" : "在其他应用上方显示  T");
    }
    public void ChangePin(bool value)
    {
        presentation.IsAlwaysOnTop = value;
        RenderPin();
        Wake();
    }
    internal bool CheckingCursor => idle.IsEnabled;
    void CheckPointer()
    {
        if (goingAway || PassThrough || dragging || resizing || FullScreen || Engaged?.Invoke() == true)
            return;
        if (saveAfter > 0 && Environment.TickCount64 >= saveAfter)
        {
            saveAfter = 0;
            Save?.Invoke();
        }
        GetCursorPos(out var point);
        var loc = AppWindow.Position;
        var size = AppWindow.Size;
        if (point.X >= loc.X && point.X < loc.X + size.Width && point.Y >= loc.Y && point.Y < loc.Y + size.Height &&
            (point.X != prior.X || point.Y != prior.Y || point.Y < loc.Y + 34 * Scale && BarVisible))
            Wake();
        else if (Environment.TickCount64 - changed > 2700 && BarVisible)
        {
            ControlsVisible(false);
        }
        prior = point;
    }
    void Wake()
    {
        changed = Environment.TickCount64;
        if (!BarVisible && !FullScreen && !PassThrough)
            ControlsVisible(true);
    }
    public void Present(Preferences prefs, WindowId owner)
    {
        var screen = DisplayArea.GetFromWindowId(owner, DisplayAreaFallback.Primary);
        if (!string.IsNullOrEmpty(prefs.Monitor))
        {
            var screens = DisplayArea.FindAll();
            for (int i = 0; i < screens.Count; i++)
            {
                var candidate = screens[i];
                if (candidate.DisplayId.Value.ToString() == prefs.Monitor)
                {
                    screen = candidate;
                    break;
                }
            }
        }
        var area = screen.WorkArea;
        AppWindow.Move(new PointInt32(area.X + area.Width / 2, area.Y + area.Height / 2));
        SetMinimumSize();
        int w = (int)Math.Round(preset * Scale), h = (int)Math.Round(height * Scale);
        int pad = (int)(21 * Scale);
        int x = prefs.MiniX >= 0 ? area.X + (int)((area.Width - w) * Math.Clamp(prefs.MiniX, 0, 1)) : area.X + area.Width - w - pad;
        int y = prefs.MiniY >= 0 ? area.Y + (int)((area.Height - h) * Math.Clamp(prefs.MiniY, 0, 1)) : area.Y + area.Height - h - pad;
        Place(area, x, y, false);
        currentMonitor = DisplayName;
        if (prefs.MiniAspect is >= .25 and <= 4 && handle != null)
        {
            Aspect = prefs.MiniAspect;
            Place(area, x, y, false);
        }
        AppWindow.Show(false);
        if (prefs.MiniOpacity != 100) SetOpacity(prefs.MiniOpacity);
        Wake();
        idle.Start();
    }
    public void CycleSize()
    {
        if (FullScreen)
            return;
        var a = Area;
        var p = AppWindow.Position;
        var s = AppWindow.Size;
        double dx = (p.X - a.X) / (double)Math.Max(1, a.Width - s.Width), dy = (p.Y - a.Y) / (double)Math.Max(1, a.Height - s.Height);
        preset = preset < 300 ? 344 : preset < 395 ? 440 : 264;
        height = preset * .5625;
        int w = (int)Math.Round(preset * Scale);
        Place(a, a.X + (int)((a.Width - w) * dx), a.Y + (int)((a.Height - w * .5625) * dy), false);
        Wake();
        Save?.Invoke();
    }
    void Place(RectInt32 area, int x, int y, bool snap)
    {
        int w = Math.Min((int)Math.Round(preset * Scale), area.Width);
        int h = Math.Min((int)Math.Round(height * Scale), area.Height);
        if (Aspect > 0)
        {
            var fitted = Fit(area, w, Aspect);
            w = fitted.Width;
            h = fitted.Height;
        }
        int right = area.X + area.Width - w, bottom = area.Y + area.Height - h;
        if (snap)
        {
            if (x - area.X < 14 * Scale)
                x = area.X;
            if (right - x < 14 * Scale)
                x = right;
            if (y - area.Y < 14 * Scale)
                y = area.Y;
            if (bottom - y < 14 * Scale)
                y = bottom;
        }
        AppWindow.MoveAndResize(new RectInt32(Math.Clamp(x, area.X, right), Math.Clamp(y, area.Y, bottom), w, h));
    }
    public Preferences Remember(Preferences prefs)
    {
        var a = Area;
        var p = AppWindow.Position;
        var s = AppWindow.Size;
        if (FullScreen || presentation.State == OverlappedPresenterState.Minimized)
            return prefs;
        ReadSize();
        StoreScreen();
        double x = (p.X - a.X) / (double)Math.Max(1, a.Width - s.Width), y = (p.Y - a.Y) / (double)Math.Max(1, a.Height - s.Height);
        return prefs with
        {
            Monitor = DisplayName,
            MiniAspect = Aspect,
            MiniOpacity = OpacityPercent,
            MiniScreens = placements.Values.TakeLast(12).ToArray(),
            Pin = PinOn,
            MiniWidth = preset,
            MiniHeight = height,
            MiniX = Math.Clamp(x, 0, 1),
            MiniY = Math.Clamp(y, 0, 1)
        };
    }
    public bool Park()
    {
        if (goingAway || PassThrough || FullScreen || dragging || resizing ||
            presentation.State != OverlappedPresenterState.Restored || Surface.Children.Count != 0)
            return false;
        idle.Stop();
        saveAfter = 0;
        AppWindow.Hide();
        return true;
    }
    public void Dismiss()
    {
        if (goingAway)
            return;
        goingAway = true;
        EndTools();
        idle.Stop();
        idle.Tick -= CheckIdle;
        AppWindow.Changed -= WindowChanged;
        AppWindow.Closing -= BeforeClose;
        Pinned = null;
        Reposition = null;
        PlayerKey = null;
        ReleaseSpace = LostFocus = null;
        Engaged = null;
        Save = null;
        Restore = null;
        Finish = null;
        Surface.Children.Clear();
        Close();
    }
}

internal sealed partial class Shell
{
    void SetPinned(bool value)
    {
        mini?.ChangePin(value);
        SetPreference(prefs with
        {
            Pin = value
        });
    }
    void RememberMini()
    {
        if (mini == null)
            return;
        prefs = mini.Remember(prefs);
        db.Save(prefs);
    }
    MiniPlayer? automaticMini;

    void SyncSmartMini()
    {
        if (closing) return;
        if (!minimized)
        {
            if (automaticMini != null && mini == automaticMini && !modal)
            {
                automaticMini = null;
                RestoreMain();
            }
            return;
        }
        if (!prefs.SmartMini || miniMode || now == null || !canDetach || !shownStream || modal ||
            windowFull || loginWindow != null || libraryWindow != null || deck?.Choosing == true ||
            web is { PromptVisible: true } || web is { Paused: true } ||
            media != null && media.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Playing)
            return;
        ToggleMini();
        if (miniMode) automaticMini = mini;
    }
    void ToggleMini()
    {
        if (now == null || closing || modal)
            return;
        if (miniMode)
        {
            RestoreMain();
            return;
        }
        if (!canDetach)
        {
            Toast(playerWork == null ? "当前内容无法使用桌面小窗" : "请等待画面加载完成");
            return;
        }
        try
        {
            if (windowFull)
                SetFullScreen(false, false);
            if (parkedMini != null)
            {
                miniExpiry!.Stop();
                mini = parkedMini;
                parkedMini = null;
                mini.SwitchItem(now);
                mini.RestoreHint(KeyFor(VirtualKey.P));
                if (mini.PinOn != prefs.Pin) mini.ChangePin(prefs.Pin);
            }
            else
            {
                mini = new MiniPlayer(now, prefs);
                BindVideoSurface(mini.Surface);
            }
            mini.Finish = () => DispatcherQueue.TryEnqueue(() => { if (miniMode) EndPlayback(); });
            mini.Restore = () => DispatcherQueue.TryEnqueue(() => { if (miniMode) RestoreMain(); });
            mini.Reposition = QueueMiniBounds;
            mini.InputChanged = () =>
            {
                if (mini?.PassThrough == true) { CancelSpace(); ConcealBar(); }
                else ShowScreenControls();
            };
            mini.Pinned = SetPinned;
            mini.Save = RememberMini;
            mini.PlayerKey = PlaybackShortcut;
            mini.ReleaseSpace = EndSpace;
            mini.LostFocus = CancelSpace;
            mini.Engaged = () => deck?.Engaged == true;
            DetachScreenControls();
            ClosePoster();
            mini.Present(prefs, AppWindow.Id);
            web?.Reparent(mini.Hwnd);
            UnmountNative();
            CloseDiscussion(false);
            miniMode = true;
            RefreshTimeline();
            playHost.Visible(false);
            pageHost.Visible(true);
            RestoreCards();
            MountNative();
            AttachPlayerBar();
            AdjustMiniQuality();
            SyncComments();
            ResizeLayout();
            UpdateTop();
            RefreshVideoBounds();
            DispatcherQueue.TryEnqueue(RefreshVideoBounds);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            try
            {
                web?.Reparent(Handle);
            }
            catch (Exception error) { App.Log(error); }
            FinishMini();
            RenderWatch();
            Toast("无法打开桌面小窗，已保留原播放器");
        }
    }
    bool miniBoundsQueued;
    void QueueMiniBounds()
    {
        if (miniBoundsQueued || closing || !miniMode) return;
        miniBoundsQueued = DispatcherQueue.TryEnqueue(() =>
        {
            miniBoundsQueued = false;
            if (!closing && miniMode) RefreshVideoBounds();
        });
    }
    void RestoreMain()
    {
        if (!miniMode || closing)
            return;
        if (IsPlayerFullScreen)
            SetFullScreen(false, false);
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
                p.Restore();
            web?.Reparent(Handle);
        }
        catch (Exception ex) { App.Log(ex); Toast("无法还原，视频仍在桌面小窗中"); return; }
        DetachScreenControls();
        UnmountNative();
        FinishMini(park: true);
        AdjustMiniQuality();
        SyncComments();
        RenderWatch();
        Activate();
    }
    MiniPlayer? parkedMini;
    DispatcherTimer? miniExpiry;
    void DropMiniWindow()
    {
        miniExpiry?.Stop();
        var old = parkedMini;
        parkedMini = null;
        old?.Dismiss();
    }
    void FinishMini(bool park = false)
    {
        automaticMini = null;
        if (mini == null)
        {
            miniMode = false;
            return;
        }
        RememberMini();
        var old = mini;
        mini = null;
        miniMode = false;
        if (!park || closing || memoryTight || prefs.Performance == PerformanceMode.Economy || !old.Park())
        {
            old.Dismiss();
            return;
        }
        parkedMini = old;
        if (miniExpiry == null)
        {
            miniExpiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            miniExpiry.Tick += (_, _) => DropMiniWindow();
        }
        miniExpiry.Start();
    }
}
