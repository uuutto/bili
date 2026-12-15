using Windows.Media.Playback;

namespace Bili.Desktop;

// Positions are derived from the playback clock, including speed changes.
// Only active lines own XAML elements. No animation work while paused or off.
internal sealed class NativeComments : IDisposable
{
    readonly MediaPlaybackSession session;
    readonly Bullet[] items;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly List<(Bullet Item, TranslateTransform Transform, Grid Label, double Life)> active = [];
    readonly double[] lanes = new double[9];
    int index;
    double last = -1, width, height;
    bool disposed;
    public Canvas Layer { get; } = new() { IsHitTestVisible = false, Opacity = .94 };

    public NativeComments(MediaPlaybackSession player, Bullet[] lines)
    {
        session = player;
        items = lines;
        timer.Tick += Tick;
        session.SeekCompleted += Seek;
        Sync();
    }

    void Seek(MediaPlaybackSession sender, object args) => Layer.DispatcherQueue.TryEnqueue(() =>
    {
        if (!disposed) { last = -1; Render(); }
    });

    public void Sync()
    {
        if (disposed) return;
        if (session.PlaybackState == MediaPlaybackState.Playing)
        {
            if (!timer.IsEnabled) timer.Start();
        }
        else timer.Stop();
    }
    void Tick(object? sender, object e) => Render();

    void Render()
    {
        if (disposed || !Layer.IsLoaded || Layer.ActualWidth < 100 || Layer.ActualHeight < 80) return;
        double t = session.Position.TotalSeconds;
        if (last < 0 || t < last - .1 || t - last > 1 || width != Layer.ActualWidth || height != Layer.ActualHeight)
        {
            width = Layer.ActualWidth;
            height = Layer.ActualHeight;
            Layer.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0,0,width,height) };
            Layer.Children.Clear();
            active.Clear();
            Array.Clear(lanes);
            index = Bullet.LowerBound(items, Math.Max(0, t - .6));
        }
        last = t;
        double size = Math.Clamp(height / 22, 14, 26);
        double line = size * 1.55;
        int count = Math.Clamp((int)((height - 50) / line * .62), 1, lanes.Length - 1);
        double speed = Math.Max(80, width / 6);
        while (index < items.Length && items[index].At <= t)
        {
            var b = items[index++];
            bool fixedLine = b.Mode is 4 or 5;
            int lane = b.Mode == 4 ? count : Array.FindIndex(lanes, 0, count, free => free <= t);
            if (lane < 0 || lanes[lane] > t || active.Count >= 24) continue;
            var move = new TranslateTransform { Y = b.Mode == 4 ? Math.Max(0, height - line - 50) : lane * line + 4 };
            var label = new Grid { RenderTransform = move, MaxWidth = width * .96 };
            var shadow = Text(b.Text, size, Black, true);
            shadow.RenderTransform = new TranslateTransform { X = 1, Y = 1 };
            label.Children.Add(shadow);
            label.Children.Add(Text(b.Text, size, b.Color == 0xffffff ? White : Paint(b.Color.ToString("X6")), true));
            label.Measure(new Windows.Foundation.Size(width, line));
            double length = label.DesiredSize.Width;
            double life = fixedLine ? 4 : (width + length) / speed;
            // Reserve the lane until this line leaves. Bound density on small screens.
            lanes[lane] = b.At + life;
            Layer.Children.Add(label);
            active.Add((b, move, label, life));
        }
        for (int i = active.Count - 1; i >= 0; i--)
        {
            var (item, move, label, life) = active[i];
            double age = t - item.At;
            if (age >= life)
            {
                Layer.Children.Remove(label);
                active.RemoveAt(i);
                continue;
            }
            move.X = item.Mode switch
            {
                4 or 5 => (width - label.DesiredSize.Width) / 2,
                6 => speed * age - label.DesiredSize.Width,
                _ => width - speed * age
            };
        }
    }
    public void Dispose()
    {
        disposed = true;
        session.SeekCompleted -= Seek;
        timer.Stop();
        timer.Tick -= Tick;
        if (Layer.Parent is Panel p) p.Children.Remove(Layer);
        Layer.Children.Clear();
        active.Clear();
    }
}

internal sealed partial class Shell
{
    NativeComments? nativeComments;
    CancellationTokenSource? commentRequest;
    Bullet[]? commentCache;

    void StopNativeComments()
    {
        commentRequest?.Cancel();
        commentRequest?.Dispose();
        commentRequest = null;
        nativeComments?.Dispose();
        nativeComments = null;
    }

    void StartNativeComments()
    {
        StopNativeComments();
        if (!sessionComments || nativeStream == null || playerWork == null ||
            media?.PlaybackSession is not { } session ||
            now?.Parts.FirstOrDefault(p => p.Number == now.Page) is not { Cid: > 0 } part) return;
        commentRequest = CancellationTokenSource.CreateLinkedTokenSource(playerWork.Token);
        var token = commentRequest.Token;
        Safe(async () =>
        {
            try
            {
                var lines = commentCache ?? await catalog.CommentsAsync(part.Cid, token);
                if (token.IsCancellationRequested || media?.PlaybackSession != session) return;
                commentCache = lines;
                if (lines.Length == 0) { Toast("当前分 P 暂无弹幕"); return; }
                nativeComments = new NativeComments(session, lines);
                if (nativeView?.Parent is Grid parent)
                    parent.Children.Insert(1, nativeComments.Layer);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (CatalogError ex)
            {
                if (token.IsCancellationRequested) return;
                sessionComments = false;
                DrawComments();
                Toast(ex.Message);
            }
        });
    }
}
