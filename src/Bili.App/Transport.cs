using Windows.Media.Playback;

namespace Bili.Desktop;

/// <summary>Native MediaPlayer adapter. The same session and hit target move between windows.</summary>
internal sealed class Transport : IDisposable
{
    readonly MediaPlayer player;
    readonly MediaPlaybackSession session;
    readonly Action wake, changed, positionChanged;
    readonly Microsoft.UI.Dispatching.DispatcherQueueHandler deliverPosition;
    bool disposed;
    int pending;
    double lastVolume = .35;
    internal PictureTaps Taps
    {
        get;
    }
    public Grid Layer { get; } = Matrix();
    public Transport(MediaPlayer player, Action<double> doubleClick, Action wake, Action changed, Action positionChanged)
    {
        this.player = player;
        this.wake = wake;
        this.changed = changed;
        this.positionChanged = positionChanged;
        deliverPosition = DeliverPosition;
        session = player.PlaybackSession;
        var tap = new Border { Background = Clear };
        Taps = new PictureTaps(tap, Toggle, doubleClick);
        Layer.Add(tap);
        Layer.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => Wake()), true);
        session.PlaybackStateChanged += StateChanged;
        session.PositionChanged += PositionChanged;
    }
    void StateChanged(MediaPlaybackSession sender, object args)
    {
        Layer.DispatcherQueue.TryEnqueue(() => { if (!disposed) { changed(); Wake(); } });
    }
    void PositionChanged(MediaPlaybackSession sender, object args)
    {
        if (Interlocked.Exchange(ref pending, 1) == 0 && !Layer.DispatcherQueue.TryEnqueue(deliverPosition))
            Interlocked.Exchange(ref pending, 0);
    }
    void DeliverPosition()
    {
        Interlocked.Exchange(ref pending, 0);
        if (!disposed) positionChanged();
    }
    public void Wake()
    {
        if (!disposed)
            wake();
    }
    public void Toggle()
    {
        if (disposed)
            return;
        if (session.PlaybackState == MediaPlaybackState.Playing)
            player.Pause();
        else
        {
            if (session.CanSeek && session.NaturalDuration.TotalSeconds - session.Position.TotalSeconds < .06)
                session.Position = TimeSpan.Zero;
            player.Play();
        }
        Wake();
    }
    public void Seek(double seconds)
    {
        if (disposed || !session.CanSeek || !double.IsFinite(seconds))
            return;
        session.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, session.NaturalDuration.TotalSeconds)));
        Wake();
        changed();
    }
    public void Mute()
    {
        if (disposed)
            return;
        if (player.Volume <= 0)
        {
            player.Volume = lastVolume;
            player.IsMuted = false;
        }
        else
        {
            lastVolume = player.Volume;
            player.IsMuted = !player.IsMuted;
        }
        Wake();
        changed();
    }
    public void SetLevel(int level)
    {
        if (disposed)
            return;
        if (player.Volume > 0)
            lastVolume = player.Volume;
        player.Volume = Math.Clamp(level, 0, 100) / 100d;
        player.IsMuted = level <= 0;
        Wake();
        changed();
    }
    public void AdjustVolume(int wheel)
    {
        if (disposed || wheel == 0)
            return;
        int current = player.IsMuted ? 0 : (int)Math.Round(player.Volume * 100);
        SetLevel(current + 5 * Math.Sign(wheel));
    }
    public bool SetSpeed(double value)
    {
        if (disposed || !PlaybackPolicy.ValidSpeed(value) || !session.IsSupportedPlaybackRateRange(value, value))
            return false;
        session.PlaybackRate = value;
        Wake();
        changed();
        return true;
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        session.PlaybackStateChanged -= StateChanged;
        session.PositionChanged -= PositionChanged;
    }
}
