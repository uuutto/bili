using System.Globalization;
using Microsoft.UI.Xaml.Data;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    public event Action? ClockChanged;
    public double Buffered
    {
        get; private set;
    }

    public Task SetCompactClockAsync(bool compact) => firstParty && MediaRevision > 0
        ? MediaScriptAsync($"window.__biliDesktop?.reduceClock({(compact ? "true" : "false")},{MediaRevision})")
        : Task.CompletedTask;

    public double Position
    {
        get; private set;
    }
    public double Duration
    {
        get; private set;
    }

    void ReceiveClock(string message)
    {
        // Only media times (in milliseconds) are accepted. The page can
        // neither supply script nor select a local file via the bridge.
        if (!firstParty || message.Length is < 14 or > 38)
            return;
        var data = message.AsSpan(9);
        int colon = data.IndexOf(':');
        int last = data.LastIndexOf(':');
        if (colon < 1 || last <= colon + 1 ||
            !int.TryParse(data[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int pos) ||
            !int.TryParse(data[(colon + 1)..last], NumberStyles.None, CultureInfo.InvariantCulture, out int length) ||
            !int.TryParse(data[(last + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int buffered) ||
            pos > length || buffered > length || length > 604800000)
            return;
        // One complete snapshot triggers one UI and bookmark update.
        Buffered = buffered / 1000d;
        Position = pos / 1000d;
        Duration = length / 1000d;
        ClockChanged?.Invoke();
    }
    public async Task<bool> SeekAsync(double seconds)
    {
        if (!firstParty || !Visible || Duration <= 0 || !double.IsFinite(seconds))
            return false;
        var position = Math.Clamp(seconds, 0, Duration).ToString("0.###", CultureInfo.InvariantCulture);
        return await MediaScriptAsync($"window.__biliDesktop?.seek({position},{MediaRevision})") == "true";
    }
}

/// <summary>A WinUI timeline outside the browser child window. Only commit the end of a drag.</summary>
internal sealed class Timeline
{
    sealed class ClockLabel : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is double seconds ? Label(seconds) : "";
        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }

    public readonly Grid View = Matrix();
    public readonly TextBlock Current = Text("00:00", 12, White, true);
    public readonly TextBlock Total = Text(" / --:--", 12, Paint("ACB8C0"));
    readonly ScaleTransform fill = new() { ScaleX = 0 };
    readonly Border marker = new() { Width = 2, Height = 10, Background = White, HorizontalAlignment = Horizontal.Left, IsHitTestVisible = false };
    public string PreviewText { get; private set; } = "";
    public double BufferedFraction => fill.ScaleX;
    readonly Slider track = new()
    {
        Minimum = 0,
        Maximum = 1,
        StepFrequency = .1,
        SmallChange = 5,
        LargeChange = 30,
        IsEnabled = false,
        IsThumbToolTipEnabled = true,
        ThumbToolTipValueConverter = new ClockLabel(),
        HorizontalAlignment = Horizontal.Stretch,
        VerticalAlignment = Vertical.Center
    };
    readonly Action<double> seek;
    bool writing, dragging, queued, hover;
    double lastDuration, lastPosition;
    public bool Engaged => dragging || hover || track.FocusState == FocusState.Keyboard;
    public Timeline(Action<double> seek, bool compact)
    {
        this.seek = seek;
        View.PointerEntered += (_, _) => hover = true;
        View.PointerExited += (_, _) => { hover = false; ClearPreview(); };
        View.RequestedTheme = ElementTheme.Dark;
        // WinUI's default slider has a 32-DIP native hit target. Keep the
        // independent buffered strip on the same baseline, also at 125% DPI.
        View.Height = track.Height = 32;
        if (compact)
            View.Margin = new Thickness(0, -3, 0, -3);
        track.MinWidth = 24;
        track.Foreground = VideoAccent;
        track.Background = Clear;
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            track.Resources["SliderThumbBackground" + state] = VideoAccent;
            track.Resources["SliderTrackValueFill" + state] = VideoAccent;
            track.Resources["SliderTrackFill" + state] = Clear;
        }
        AutomationProperties.SetName(track, "播放进度（秒）");
        var buffer = Matrix();
        buffer.IsHitTestVisible = false;
        buffer.Height = 4;
        buffer.CornerRadius = new CornerRadius(2);
        buffer.Background = Paint("FFFFFF", 50);
        buffer.Add(new Border { Background = Paint("FFFFFF", 84), RenderTransform = fill });
        View.Add(buffer);
        View.Add(track);
        marker.Visible(false);
        View.Add(marker);
        track.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (track.IsEnabled && track.ActualWidth > 22)
                PreviewAt((e.GetCurrentPoint(track).Position.X - 9) / (track.ActualWidth - 18));
        }), true);
        track.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(track);
            if (p.Properties.IsLeftButtonPressed || p.IsInContact)
                BeginDrag();
        }), true);
        void Release(object sender, PointerRoutedEventArgs args)
        {
            EndDrag();
        }
        track.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Release), true);
        track.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(Release), true);
        track.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) =>
        {
            dragging = queued = false;
            Update(lastPosition, lastDuration);
        }), true);
        track.ValueChanged += (_, e) =>
        {
            if (writing || !track.IsEnabled)
                return;
            Current.Text = Label(e.NewValue);
            if (!dragging)
                Commit();
        };
    }
    internal Chapter[] Chapters { get; private set; } = [];
    readonly Canvas ticks = new() { IsHitTestVisible = false, Height = 8, VerticalAlignment = Vertical.Center };
    internal void SetChapters(Chapter[] chapters)
    {
        if (chapters.Length == 0) return;
        Chapters = chapters;
        View.Add(ticks);
        foreach (var chapter in chapters)
            ticks.Children.Add(new Border { Background = White, Width = 2, Height = 8, CornerRadius = new CornerRadius(1) });
        ticks.SizeChanged += (_, _) => PositionChapters();
        PositionChapters();
    }
    void PositionChapters()
    {
        for (int i = 0; i < Chapters.Length; i++)
        {
            int at = Chapters[i].Seconds;
            ticks.Children[i].Visibility = at > 0 && at < lastDuration ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(ticks.Children[i], 8 + Math.Max(0, ticks.ActualWidth - 18) * at / Math.Max(1, lastDuration));
        }
    }
    internal Action<double, double>? PreviewFrame;
    internal Action? HideFrame;
    internal void PreviewAt(double ratio)
    {
        if (!track.IsEnabled || dragging)
            return;
        ratio = Math.Clamp(ratio, 0, 1);
        PreviewText = Label(track.Maximum * ratio);
        var chapter = Chapters.LastOrDefault(c => c.Seconds <= track.Maximum * ratio);
        Current.Text = chapter == null ? PreviewText : PreviewText + "  " + chapter.Title;
        Current.Foreground = VideoAccent;
        marker.Margin = new Thickness(8 + ratio * Math.Max(0, track.ActualWidth - 18), 0, 0, 0);
        marker.Visible(true);
        PreviewFrame?.Invoke(ratio, track.Maximum * ratio);
    }
    internal void ClearPreview()
    {
        HideFrame?.Invoke();
        PreviewText = "";
        Current.Text = Label(track.Value);
        Current.Foreground = White;
        marker.Visible(false);
    }
    internal void BeginDrag()
    {
        if (track.IsEnabled)
        {
            ClearPreview();
            dragging = true;
        }
    }
    internal void EndDrag()
    {
        if (!dragging)
            return;
        dragging = false;
        Commit();
    }
    void Commit()
    {
        if (queued)
            return;
        queued = true;
        // Track clicks can raise ValueChanged before the routed press reaches us.
        // Coalesce them, keyboard repeats and the final thumb event in one turn.
        track.DispatcherQueue.TryEnqueue(() =>
        {
            if (!queued)
                return;
            queued = false;
            if (dragging || !track.IsLoaded || !track.IsEnabled)
                return;
            seek(track.Value);
        });
    }
    static string Label(double value) => Display.Duration((int)Math.Max(0, value));
    public void Update(double position, double duration, double buffered = -1)
    {
        if (buffered >= 0)
            fill.ScaleX = duration > 0 ? Math.Clamp(buffered / duration, 0, 1) : 0;
        if (duration > 0 && lastDuration == duration && lastPosition == position && track.IsEnabled &&
            Math.Abs(position - track.Value) < .1)
            return;
        bool resized = lastDuration != duration;
        lastDuration = duration;
        if (resized) PositionChapters();
        lastPosition = position;
        if (duration > 0 && (queued || dragging))
            return;
        writing = true;
        try
        {
            bool valid = duration > 0;
            if (!valid)
            {
                queued = dragging = false;
                ClearPreview();
            }
            track.IsEnabled = valid;
            track.Maximum = valid ? duration : 1;
            track.Value = Math.Clamp(position, 0, track.Maximum);
            string stamp = Label(position), length = valid ? " / " + Label(duration) : " / --:--";
            if (PreviewText == "" && Current.Text != stamp)
                Current.Text = stamp;
            if (Total.Text != length)
                Total.Text = length;
        }
        finally { writing = false; }
    }
}

internal sealed partial class Shell
{
    Timeline? timeline;

    void RefreshTimeline()
    {
        if (now is not { IsLive: false })
            return;
        double position = 0, length = 0, buffer = 0;
        if (shownStream && web is { } host)
        {
            position = host.Position;
            length = host.Duration;
            buffer = host.Buffered;
        }
        else if (shownStream && media is { } player)
        {
            position = player.PlaybackSession.Position.TotalSeconds;
            length = player.PlaybackSession.NaturalDuration.TotalSeconds;
            buffer = length;
        }
        if (lineProgress != null)
            lineProgress.ScaleX = length > 0 ? Math.Clamp(position / length, 0, 1) : 0;
        if (screenPopup?.IsOpen == true)
            timeline?.Update(position, length, buffer);
    }

    void SeekVideo(double value)
    {
        if (!modal && shownStream && now?.IsLive == false)
        {
            deck?.Flash(value <= 0 ? "从头播放" : "跳至 " + Display.Duration((int)value));
            ShowScreenControls();
        }
        if (!modal && shownStream && transport != null)
        {
            transport.Seek(value);
            return;
        }
        if (modal || !shownStream || web is not { Duration: > 0 } host)
            return;
        int seq = generation;
        Safe(async () =>
        {
            var ok = await host.SeekAsync(value);
            if (seq != generation || web != host || closing)
                return;
            if (!ok)
            {
                RefreshTimeline();
                Toast("暂时无法跳转，请检查播放器内的提示");
            }
        });
    }
}
