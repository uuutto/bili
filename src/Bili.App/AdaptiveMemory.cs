using System.Runtime.InteropServices;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo
    {
        public uint Length, Load;
        public ulong Total, Available, PageFile, FreePageFile, Virtual, FreeVirtual, Extended;
    }
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryInfo info);

    readonly DispatcherTimer memorySample = new() { Interval = TimeSpan.FromSeconds(10) };
    bool memoryTight, parkedFeed, minimized;
    double CoverBudget => memoryTight || minimized ? 0 : PlaybackPolicy.Preload(prefs);

    void CheckBudget(object? sender, object args)
    {
        var info = new MemoryInfo { Length = (uint)Marshal.SizeOf<MemoryInfo>() };
        if (!GlobalMemoryStatusEx(ref info)) return;
        bool tight = info.Load >= (memoryTight ? 84u : 90u) ||
            info.Available < (memoryTight ? 1400UL : 900UL) * 1024 * 1024;
        lowHeadroom = info.Load >= 82 || info.Available < 2UL * 1024 * 1024 * 1024;
        if (lowHeadroom) standby.LimitIdle(5);
        ApplyBudget(tight);
        if (recentVideo != null && Environment.TickCount64 >= recentVideoUntil) recentVideo = null;
        if (!foreground && now == null && standby.Occupied) DropStandby();
    }
    void ApplyBudget(bool tight)
    {
        if (memoryTight == tight) return;
        memoryTight = tight;
        if (tight) ClearDecodedCovers();
        if (tight)
        {
            DropMiniWindow();
            DropStandby();
            recentVideo = null;
            HideFrame();
            ReleaseFrameImages();
            if (OnWatch) ReleaseHiddenCards();
        }
        if (cards != null) cards.VerticalCacheLength = CoverBudget;
    }
    void WindowBudget()
    {
        bool hidden = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (minimized == hidden || closing) return;
        minimized = hidden;
        if (hidden) ClearDecodedCovers();
        // Wait for the native presenter transition before reparenting video.
        DispatcherQueue.TryEnqueue(SyncSmartMini);
        if (hidden)
        {
            memorySample.Stop();
            HideFrame();
            ReleaseFrameImages();
            if (PublicFeed && cards != null)
            {
                RememberScroll();
                parkedFeed = true;
                cards.ItemsSource = null;
            }
        }
        else
        {
            CheckBudget(null, EventArgs.Empty);
            memorySample.Start();
            if (parkedFeed)
            {
                parkedFeed = false;
                if (!OnWatch && automaticMini == null) ApplyFeed(true);
                else suspendedFeed = true;
            }
        }
        if (cards != null) cards.VerticalCacheLength = CoverBudget;
    }
}
