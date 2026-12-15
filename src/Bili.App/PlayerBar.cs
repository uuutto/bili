namespace Bili.Desktop;

/// <summary>One native control surface for station, live, local and floating playback.</summary>
internal sealed class PlayerBar
{
    public readonly Grid Root = Matrix("*", "a a");
    public readonly Timeline? Timeline;
    public readonly Button Play = Tool("Play", "播放  空格");
    public readonly Button Next = Tool("Play", "播放下一条");
    public readonly Button Sound = Tool("Volume2", "静音  M");
    public readonly Button Focus, Floating, Full;
    readonly bool floating;
    public readonly Button Rate = Word("1×", "播放速度");
    public readonly Button Quality = Word("自动", "选择清晰度");
    public readonly Button Danmaku = Word("弹幕", "切换弹幕");
    public readonly Button Queue = Tool("ListVideo", "播放队列  Q");
    public readonly Button More = Tool("Ellipsis", "更多播放选项");
    public readonly Slider Volume;
    readonly Grid row = Matrix("a * a", "a");
    readonly StackPanel leading = Stack(1, true);
    readonly StackPanel trailing = Stack(1, true);
    readonly StackPanel soundGroup = Stack(0, true);
    readonly DispatcherTimer volumeDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool volumeHover;
    uint? volumePointer;
    readonly StackPanel time = Stack(0, true);
    readonly TextBlock status = Text("", 12, VideoAccent, true);
    readonly bool compact, live, online;
    public bool NativeOnline { get; set; }
    bool over, volumeOpen, liveQuality, nativeQuality;
    public MenuFlyout? Menu
    {
        get; set;
    }
#if BILI_QA
    public bool KeepOpen { get; set; }
    public bool Choosing => Menu != null || KeepOpen;
#else
    public bool Choosing => Menu != null;
#endif
    public bool Engaged => over || KeepVolume || Choosing || Timeline?.Engaged == true;
    public bool HasMessage
    {
        get; private set;
    }
    public bool HasQueue
    {
        get; private set;
    }

    static Button Tool(string icon, string help)
    {
        var b = Btn(icon, null, fg: White, tip: help, icon: 17);
        b.Padding = new Thickness(0);
        b.MinWidth = 0;
        b.Width = b.Height = 32;
        return b;
    }
    static Button Word(string label, string help)
    {
        var b = Btn(null, label, fg: White, tip: help, size: 13);
        b.MinWidth = 38;
        b.Height = 31;
        b.Padding = Inset(7, 0);
        return b;
    }

    readonly string nextKey;
    public PlayerBar(Func<VirtualKey, string> keyFor, bool compact, bool live, bool online, bool full, bool focused, bool floating, Action<double> seek)
    {
        nextKey = keyFor(VirtualKey.N);
        this.compact = compact;
        this.live = live;
        this.online = online;
        this.floating = floating;
        Focus = Tool(focused ? "ExitTheater" : "Theater", live
            ? (focused ? "退出极简模式  " : "极简模式  ") + keyFor(VirtualKey.J)
            : (focused ? "退出专注  " : "专注模式  ") + keyFor(VirtualKey.F));
        Floating = Tool(floating ? "RestorePicture" : "PictureInPicture2", (floating ? "还原主窗口  " : "小窗播放  ") + keyFor(VirtualKey.P));
        Full = Tool(full ? "Minimize2" : "Maximize", full ? "退出全屏  Esc" : "全屏  F11");
        Root.RequestedTheme = ElementTheme.Dark;
        Root.Padding = compact ? new Thickness(4, 0, 4, 3) : new Thickness(9, 1, 9, 8);
        Root.Background = Paint("0E141A", 238);
        Root.CornerRadius = new CornerRadius(compact ? 9 : 13);
        Root.BorderBrush = Paint("FFFFFF", 31);
        Root.BorderThickness = new Thickness(1);
        AutomationProperties.SetName(Root, "播放控制栏");
        Root.PointerEntered += (_, _) => over = true;
        Root.PointerExited += (_, _) => { over = false; VolumeHover(false); Timeline?.ClearPreview(); };
        if (!live)
        {
            Timeline = new Timeline(seek, compact);
            Root.Add(Timeline.View);
            time.Children.Add(Timeline.Current);
            time.Children.Add(Timeline.Total);
        }
        else
        {
            Root.Padding = Inset(compact ? 4 : 9, compact ? 3 : 6);
            time.Children.Add(new Border { Width = 6, Height = 6, Background = VideoAccent, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 6, 0) });
            time.Children.Add(Text("直播", 12, White, true));
        }
        time.Margin = Inset(compact ? 4 : 9, 0);
        time.VerticalAlignment = Vertical.Center;
        leading.Children.Add(Play);
        var skip = Matrix();
        skip.Width = 17;
        skip.Height = 17;
        skip.Add(Icon("Play", White, 14, true)).Margin = new Thickness(0, 0, 3, 0);
        skip.Add(new Border { Width = 2, Height = 12, Background = White, CornerRadius = new CornerRadius(1), HorizontalAlignment = Horizontal.Right });
        Next.Content = skip;
        leading.Children.Add(Next);
        Volume = VolumeSlider(compact ? "小窗音量" : "音量", compact ? 64 : 88, true);
        Volume.Height = 32;
        Volume.Margin = compact ? new Thickness(0, -2, 0, -2) : new Thickness(0);
        // A non-null transparent background makes the full path, including
        // template padding between the button and thumb, one hit target.
        soundGroup.Background = Clear;
        soundGroup.Children.Add(Sound);
        soundGroup.Children.Add(Volume);
        soundGroup.PointerEntered += (_, _) => VolumeHover(true);
        soundGroup.PointerExited += (_, _) => VolumeHover(false);
        soundGroup.GotFocus += (_, _) => UpdateVolume();
        soundGroup.LostFocus += (_, _) => UpdateVolume();
        Volume.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(Volume);
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                ? p.Properties.IsLeftButtonPressed : p.IsInContact)
                BeginVolumeDrag(e.Pointer.PointerId);
        }), true);
        void Released(object sender, PointerRoutedEventArgs e)
        {
            bool Inside(FrameworkElement target)
            {
                var at = e.GetCurrentPoint(target).Position;
                return at.X >= 0 && at.X < target.ActualWidth && at.Y >= 0 && at.Y < target.ActualHeight;
            }
            EndVolumeDrag(e.Pointer.PointerId, Inside(Root), Inside(soundGroup));
        }
        Volume.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Released), true);
        Volume.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((sender, e) =>
        {
            // Slider may release its own capture before the handled release bubbles up.
            if (e.GetCurrentPoint(Volume).IsInContact)
                CancelVolumeDrag(e.Pointer.PointerId);
            else
                Released(sender, e);
        }), true);
        Volume.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, e) => CancelVolumeDrag(e.Pointer.PointerId)), true);
        Root.Unloaded += (_, _) => { ResetVolume(); ClearNotice(null, EventArgs.Empty); };
        leading.Children.Add(soundGroup);
        var middle = Matrix();
        time.HorizontalAlignment = Horizontal.Left;
        status.Margin = Inset(6, 0);
        status.HorizontalAlignment = Horizontal.Left;
        middle.Add(time);
        middle.Add(status);
        middle.Add(restart);
        restart.Visible(false);
        status.Visible(false);
        row.Add(leading);
        row.Add(middle, 1);
        foreach (var control in new[] { Danmaku, Rate, Quality, Queue, More, Focus, Floating, Full })
            trailing.Children.Add(control);
        row.Add(trailing, 2);
        Root.Add(row, 0, 1);
        if (compact)
        {
            foreach (var b in new[] { Play, Next, Sound, Focus, Floating, Full, Queue, More, Rate, Quality, Danmaku })
            {
                b.Height = 27;
                if (!double.IsNaN(b.Width))
                    b.Width = 27;
            }
        }
        Root.SizeChanged += (_, _) => Arrange();
        Arrange();
    }
    readonly Button restart = Btn(null, "从头播放", fg: VideoAccent, size: 12);
    bool resuming;
    readonly DispatcherTimer noticeTimer = new();
    void TimeNotice(int ms)
    {
        noticeTimer.Stop();
        noticeTimer.Tick -= ClearNotice;
        noticeTimer.Tick += ClearNotice;
        noticeTimer.Interval = TimeSpan.FromMilliseconds(ms);
        noticeTimer.Start();
    }
    void ClearNotice(object? sender, object args)
    {
        noticeTimer.Stop();
        noticeTimer.Tick -= ClearNotice;
        resuming = false;
        if (temporaryNotice) ShowMessage("");
        else Arrange();
    }
    public void OfferRestart(Action action)
    {
        resuming = true;
        restart.Height = 26;
        restart.HorizontalAlignment = Horizontal.Left;
        restart.Click += (_, _) => { if (resuming) { ClearNotice(null, EventArgs.Empty); action(); } };
        Arrange();
        TimeNotice(5000);
    }
    public void Flash(string label)
    {
        if (HasMessage && !temporaryNotice) return;
        ShowMessage(label);
        temporaryNotice = true;
        TimeNotice(1100);
    }
    bool temporaryNotice;
    public void ShowMessage(string label)
    {
        noticeTimer.Stop();
        resuming = false;
        temporaryNotice = false;
        HasMessage = label.Length > 0;
        status.Text = label;
        status.Visible(HasMessage);
        Arrange();
    }
    bool KeepVolume => volumeHover || volumePointer.HasValue ||
        Sound.FocusState == FocusState.Keyboard || Volume.FocusState == FocusState.Keyboard;
    internal void VolumeHover(bool inside)
    {
        volumeHover = inside;
        UpdateVolume();
    }
    internal void BeginVolumeDrag(uint pointer)
    {
        volumePointer ??= pointer;
        UpdateVolume();
    }
    internal void EndVolumeDrag(uint pointer, bool onBar, bool onVolume)
    {
        if (pointer != volumePointer)
            return;
        volumePointer = null;
        over = onBar;
        volumeHover = onVolume;
        UpdateVolume();
    }
    internal void CancelVolumeDrag(uint pointer)
    {
        if (pointer == volumePointer)
            ResetVolume();
    }
    void UpdateVolume()
    {
        if (KeepVolume)
            ExpandVolume(true);
        else if (volumeOpen && !volumeDelay.IsEnabled)
        {
            volumeDelay.Tick += CloseVolume;
            volumeDelay.Start();
        }
    }
    void CloseVolume(object? sender, object args)
    {
        ExpandVolume(KeepVolume);
    }
    public void ResetVolume()
    {
        over = volumeHover = false;
        volumePointer = null;
        ExpandVolume(false);
    }
    public void ExpandVolume(bool expand)
    {
        if (volumeDelay.IsEnabled)
        {
            volumeDelay.Stop();
            volumeDelay.Tick -= CloseVolume;
        }
        if (volumeOpen == expand)
            return;
        volumeOpen = expand;
        Arrange();
    }
    public void SetNativeQuality(bool active)
    {
        nativeQuality = active;
        Arrange();
    }
    public void SetLiveQuality(bool active)
    {
        liveQuality = active;
        Arrange();
    }
    public void SetQueue(bool any, Item? next)
    {
        HasQueue = any;
        Next.IsEnabled = next != null;
        Help(Next, next == null ? "暂无下一条" : "下一条 · " + next.Title + "  " + nextKey);
        Arrange();
    }
    void Arrange()
    {
        double w = Math.Max(0, Root.ActualWidth - (compact ? 10 : 20));
        bool expand = volumeOpen || Volume.FocusState == FocusState.Keyboard;
        Volume.Width = w > 520 ? 94 : 64;
        Volume.Visible(expand);
        Focus.Visible(!floating);
        double available = w - (expand ? Volume.Width + 2 : 0) -
            (floating ? 1 : 2) * (compact ? 28 : 33);
        // Expanding the slider must never move the speaker away from the cursor.
        Next.Visible(!live && w > 242);
        restart.Visible(resuming && !HasMessage && available >= 330);
        time.Visible(restart.Visibility != Visibility.Visible && !HasMessage && available >= (live ? 195 : 206));
        if (Timeline != null)
            Timeline.Total.Visible(available >= 330);
        Danmaku.Visible((online || NativeOnline) && available >= (live ? 300 : 520));
        Rate.Visible(!live && available >= 350);
        Quality.Visible((online || nativeQuality) && (live ? liveQuality && available >= 380 : available >= 437));
        Queue.Visible(!live && HasQueue && available >= 580);
        More.Visible(available >= (compact ? 124 : 160));
    }
}
