using System.Runtime.InteropServices;

namespace Bili.Desktop;

// WebView2 and WinUI dispatch input separately. Only sample while waiting for
// input that may not reach either route. This never takes focus or moves the cursor.
internal sealed class PicturePointer : IDisposable
{
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PointInt32 point);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref PointInt32 point);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(PointInt32 point);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly Window owner;
    readonly FrameworkElement picture;
    readonly Action moved;
    PointInt32? previous;

    internal PicturePointer(Window owner, FrameworkElement picture, Action moved)
    {
        this.owner = owner;
        this.picture = picture;
        this.moved = moved;
        timer.Tick += Check;
    }

    static PointInt32? Read()
    {
#if BILI_QA
        if (PointerChecks.SampleCursor is { } sample)
            return sample;
#endif
        return GetCursorPos(out var point) ? point : null;
    }

    internal bool IsEnabled => timer.IsEnabled;
    internal void Start()
    {
        if (IsEnabled)
            return;
        // Closing a popup must not immediately reopen it under a parked mouse.
        previous = Read();
        timer.Start();
    }

    void Check(object? sender, object args)
    {
        if (!IsEnabled)
            return;
        var prior = previous;
        previous = Read();
        if (previous is not { } point || prior is not { } before ||
            point.X == before.X && point.Y == before.Y)
            return;

        // Reject other windows and separate popup windows covering the player.
        var parent = WindowNative.GetWindowHandle(owner);
        var hit = WindowFromPoint(point);
        if (hit != parent && !IsChild(parent, hit))
            return;
        if (!ScreenToClient(parent, ref point) || !picture.IsLoaded || picture.XamlRoot is not { } root)
            return;
        var origin = picture.TransformToVisual(owner.Content).TransformPoint(default);
        double x = point.X / root.RasterizationScale - origin.X;
        double y = point.Y / root.RasterizationScale - origin.Y;
        if (x >= 0 && x < picture.ActualWidth && y >= 0 && y < picture.ActualHeight)
            moved();
    }

    internal void Stop()
    {
        if (IsEnabled)
            timer.Stop();
        previous = null;
    }
    public void Dispose()
    {
        Stop();
        timer.Tick -= Check;
    }
}
