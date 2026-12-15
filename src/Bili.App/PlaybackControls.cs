namespace Bili.Desktop;

internal static partial class UI
{
    public static Slider VolumeSlider(string title, double width, bool dark)
    {
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            SmallChange = 5,
            LargeChange = 10,
            Width = width,
            Height = 34,
            VerticalAlignment = Vertical.Center,
            Foreground = dark ? White : Accent,
            IsThumbToolTipEnabled = true
        };
        if (dark)
            slider.RequestedTheme = ElementTheme.Dark;
        slider.Resources["SliderThumbBackground"] = dark ? White : Accent;
        slider.Resources["SliderThumbBackgroundPointerOver"] = dark ? White : Accent;
        slider.Resources["SliderThumbBackgroundPressed"] = dark ? White : Accent;
        AutomationProperties.SetName(slider, title);
        return slider;
    }
}

internal sealed partial class WebSurface
{
    public bool Paused { get; private set; } = true;
    public int Level
    {
        get; private set;
    }
    public int LastAudibleLevel
    {
        get; private set;
    }
    int? nextLevel;
    public bool ChangingLevel
    {
        get; private set;
    }

    public async Task<bool> PlayPauseAsync() =>
        await MediaScriptAsync("window.__biliDesktop?.playPause()") == "true";

    // Keep one request in flight. A drag always delivers its final position.
    public async Task SetLevelAsync(int level)
    {
        if (disposed || !SoundReady)
            return;
        nextLevel = Math.Clamp(level, 0, 100);
        if (ChangingLevel)
            return;
        ChangingLevel = true;
        try
        {
            while (!disposed && nextLevel is int value)
            {
                nextLevel = null;
                await MediaScriptAsync($"window.__biliDesktop?.setVolume({value})");
            }
        }
        finally
        {
            ChangingLevel = false;
            if (!disposed)
                SoundChanged?.Invoke();
        }
    }
}

internal sealed partial class Shell
{
    Button? playToggle;
    Slider? webVolume;
    bool syncingLevel;
    readonly List<(Button Button, double MinWidth)> toolbarLabels = [];

    Button ToolbarButton(double minWidth, Button button)
    {
        toolbarLabels.Add((button, minWidth));
        return button;
    }
    void ResetTransportButtons()
    {
        toolbarLabels.Clear();
        siteAction = soundButton = laterAction = qualityAction = playToggle = null;
        webVolume = null;
    }

    void ToggleWebPlayback()
    {
        if (web is not { } current)
            return;
        Safe(async () =>
        {
            if (!await current.PlayPauseAsync() && current == web)
                Toast("请先在播放器内处理提示，或等待画面就绪");
        });
    }
    void BindVideoSurface(Grid area)
    {
        // Normally WebView2 receives the input. During a parent switch or
        // focus transition WinUI can receive it on the backing surface.
        area.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) =>
        {
            if (web != null && area == (miniMode ? mini?.Surface : screen))
                ShowScreenControls();
        }), true);
        _ = new PictureTaps(area, () =>
        {
            if (web != null && shownStream && !modal)
                ToggleWebPlayback();
        }, ratio => { if (web != null) PictureGesture(ratio); });
        area.PointerWheelChanged += (_, e) =>
        {
            if (modal || !shownStream || ControlDown || MenuDown)
                return;
            var pointer = e.GetCurrentPoint(area).Properties;
            if (pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0)
                return;
            if (web is { SoundReady: true } current)
                AdjustWebVolume(current, pointer.MouseWheelDelta);
            else
                transport?.AdjustVolume(pointer.MouseWheelDelta);
            e.Handled = true;
        };
    }

    void AdjustWebVolume(WebSurface current, int delta)
    {
        int start = webVolume != null && current.ChangingLevel ? (int)webVolume.Value : current.Level;
        int value = Math.Clamp(start + Math.Sign(delta) * 5, 0, 100);
        if (webVolume != null)
            webVolume.Value = value;
        else
            Safe(() => current.SetLevelAsync(value));
    }

    void ResizeTransport()
    {
        foreach (var (button, minWidth) in toolbarLabels)
        {
            if (button.Content is not StackPanel label || label.Children.Count < 2)
                continue;
            bool expand = AvailableWidth >= minWidth;
            if ((label.Children[1].Visibility == Visibility.Visible) == expand)
                continue;
            label.Children[1].Visible(expand);
            label.Spacing = expand ? 8 : 0;
            button.Padding = Inset(expand ? 13 : 8, 0);
        }
    }

    int rememberedVolume;
    int? lastSoundLevel;
    bool PlaybackPaused => web?.Paused ?? (media?.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Playing);
    void RefreshWebTransport()
    {
        if (webVolume == null || playToggle == null)
            return;
        bool paused = PlaybackPaused;
        playToggle.IsEnabled = shownStream;
        if (playToggle.Tag as bool? != paused)
        {
            playToggle.Tag = paused;
            playToggle.Content = Icon(paused ? "Play" : "Pause", White, 17, true);
            Help(playToggle, paused ? "播放  空格" : "暂停  空格");
        }
        webVolume.IsEnabled = web?.SoundReady == true || media != null;
        if (web?.ChangingLevel == true)
            return;
        int level = web?.Level ?? (media is { IsMuted: false } native ? (int)Math.Round(native.Volume * 100) : 0);
        if (shownStream && lastSoundLevel is { } before && before != level && web?.SoundReady != false)
            deck?.Flash(level == 0 ? "静音" : $"音量 {level}%");
        lastSoundLevel = level;
        if (level is > 0 and <= 100 && shownStream)
            rememberedVolume = level;
        if (Math.Abs(webVolume.Value - level) >= .5)
        {
            syncingLevel = true;
            try
            {
                webVolume.Value = level;
            }
            finally { syncingLevel = false; }
        }
    }
    void RememberSound()
    {
        // A last volume event may already be in the media bridge when the
        // shell closes the current video, before its queued repaint runs.
        if (shownStream && web is { LastAudibleLevel: > 0 } host)
            rememberedVolume = host.LastAudibleLevel;
        if (rememberedVolume > 0 && rememberedVolume != prefs.Volume)
        {
            prefs = prefs with
            {
                Volume = rememberedVolume
            };
            db.Save(prefs);
        }
        rememberedVolume = 0;
    }
    void NativeChanged()
    {
        if (!shownStream || media == null || closing)
            return;
        var state = media.PlaybackSession.PlaybackState;
        cache.SetLocalPlayback(state is Windows.Media.Playback.MediaPlaybackState.Playing
            or Windows.Media.Playback.MediaPlaybackState.Buffering or Windows.Media.Playback.MediaPlaybackState.Opening);
        if (state == Windows.Media.Playback.MediaPlaybackState.Paused)
            ReportNativePosition(flush:true);
        RefreshSound();
        nextThinLine = 0;
        NativePositionChanged();
    }

    long nextThinLine;
    void NativePositionChanged()
    {
        if (!shownStream || media == null || closing) return;
        nativeComments?.Sync();
        if (completed && media.PlaybackSession is { PlaybackState: Windows.Media.Playback.MediaPlaybackState.Playing } session)
            RearmOnReplay(session.Position.TotalSeconds, session.NaturalDuration.TotalSeconds);
        // Keep scrubbing and the visible clock responsive. A hidden bar only
        // needs a thin progress line, not new sound and button state on each tick.
        if (screenPopup?.IsOpen != true)
        {
            long tick = Environment.TickCount64;
            if (tick < nextThinLine) return;
            nextThinLine = tick + 250;
        }
        RefreshTimeline();
    }

    void ConnectPlayerBar(PlayerBar bar)
    {
        lastSoundLevel = null;
        playToggle = bar.Play;
        webVolume = bar.Volume;
        soundButton = bar.Sound;
        qualityAction = bar.Quality;
        bar.NativeOnline = nativeStream != null;
        bar.SetQueue(playQueue.Count > 0, Upcoming(true));
        bar.Play.Click += (_, _) => { if (deck == bar) HandleFileKey(VirtualKey.Space); };
        bar.Next.Click += (_, _) => { if (deck == bar) AdvancePlayback(true); };
        bar.Sound.Click += (_, _) => { if (deck == bar) ToggleSound(); };
        bar.Volume.ValueChanged += (_, e) =>
        {
            if (bar != deck || syncingLevel)
                return;
            int value = (int)Math.Round(e.NewValue);
            if (web is { SoundReady: true } current)
                Safe(() => current.SetLevelAsync(value));
            else
                transport?.SetLevel(value);
        };
        bar.Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (bar != deck || ControlDown || MenuDown || modal)
                return;
            var pointer = e.GetCurrentPoint(null).Properties;
            if (pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0)
                return;
            if (web is { SoundReady: true } current)
                AdjustWebVolume(current, pointer.MouseWheelDelta);
            else
                transport?.AdjustVolume(pointer.MouseWheelDelta);
            e.Handled = true;
        }), true);
        bar.Focus.Click += (_, _) =>
        {
            if (deck != bar || miniMode || modal) return;
            if (windowFull) SetFullScreen(false, false);
            if (now?.IsLive == true) ToggleMinimal();
            else ToggleTheater();
        };
        bar.Floating.Click += (_, _) => { if (deck == bar) ToggleMini(); };
        bar.Full.Click += (_, _) => { if (deck == bar) ToggleFullScreen(); };
        bar.Queue.Click += (_, _) => Safe(ShowQueue);
        bar.Rate.Click += (_, _) => PlaybackMenu(bar.Rate, true);
        bar.Quality.Click += (_, _) => Safe(() => ShowQualities(bar.Quality));
        bar.Danmaku.Click += (_, _) => Safe(ToggleComments);
        bar.More.Click += (_, _) => PlaybackMenu(bar.More, false);
        DrawQuality();
        DrawRate();
        DrawComments();
        RefreshSound();
    }
}
