#if BILI_QA
using System.Diagnostics;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    void StartLog(string text)
    {
        mutedForCheck = true;
        LogTest($"{text} on {Environment.OSVersion.Version}, {Environment.ProcessorCount} logical CPUs");
        File.WriteAllText(Path.Combine(ResultDir, "samples.csv"), "phase,sample,processes,cpu_pct,private_ws_mib,ws_mib,private_commit_mib\n");
    }
    static void LogResources(string step)
    {
        using var p = Process.GetCurrentProcess();
        var m = new Memory { cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Memory>() };
        GetProcessMemoryInfo(p.Handle, ref m, m.cb);
        LogTest(FormattableString.Invariant($"{step} handles={p.HandleCount} privateWS={m.privateResident / 1048576d:F1} MiB managed={GC.GetTotalMemory(false) / 1048576d:F1} MiB"));
    }
    async Task TestStability(bool extended)
    {
        int switches = extended ? 60 : 30, sessions = extended ? 50 : 20;
        StartLog("Local player stability");
        if (extended) await Measure("IdleHome", 15);
        await Task.Delay(1200);
        feedScroll!.ChangeView(null, 740, null, true);
        await Task.Delay(430);
        double from = feedScroll.VerticalOffset;
        LogResources("Start");
        var file = Item.Local(SamplePath, "晨湖 · 无声短片");
        OpenItem(file);
        await Until(() => shownStream && media != null && media.PlaybackSession.Position.TotalSeconds > 0.2);
        var original = media!;
        original.Pause();
        original.PlaybackSession.Position = TimeSpan.FromSeconds(5);
        await Task.Delay(500);
        var enters = new List<double>();
        var returns = new List<double>();
        int previous = generation;
        nint firstHandle = 0;
        int sameWindow = 0;
        for (int i = 1; i <= switches; i++)
        {
            var clock = Stopwatch.StartNew();
            ToggleMini();
            await Until(() => miniMode && mini != null && mini.AppWindow.IsVisible && mini.Surface.ActualWidth > 0 && nativeView?.Parent == mini.Surface, 3000);
            if (!mini!.IsTopmost || !mini.Independent || !AbovePeer(mini.Hwnd))
                throw new Exception("invalid independent window");
            if (firstHandle == 0) firstHandle = mini.Hwnd;
            if (mini.Hwnd == firstHandle) sameWindow++;
            enters.Add(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(150);
            if (i % 3 == 0)
                mini.CycleSize();
            clock.Restart();
            RestoreMain();
            await Until(() => !miniMode && mini == null && screen?.ActualWidth > 0 && nativeView?.Parent == screen, 3000);
            returns.Add(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(150);
            if (media != original || generation != previous || Math.Abs(original.PlaybackSession.Position.TotalSeconds - 5) > .25)
                throw new Exception("media identity or playback position lost");
            if (i % 5 == 0)
                LogResources("PiP cycle " + i);
        }
        LogTest(FormattableString.Invariant($"P95 layout mount: enter {enters.Order().ElementAt((int)Math.Ceiling(.95 * switches)-1):F1} ms, restore {returns.Order().ElementAt((int)Math.Ceiling(.95 * switches)-1):F1} ms (not frame latency)"));
        AssertQA(true, $"{switches} round trips preserving paused player and its position");
        LogTest($"Shared window {sameWindow} of {switches} cycles");
        EndPlayback();
        AssertQA(parkedMini == null && miniExpiry?.IsEnabled != true, "playback end frees hidden mini and timer");
        await Task.Delay(450);
        LogTest($"Scroll {from} -> {feedScroll.VerticalOffset}");
        AssertQA(Math.Abs(feedScroll.VerticalOffset - from) < 5, "feed stays at prior offset");
        for (int i = 1; i <= sessions; i++)
        {
            OpenItem(file);
            await Until(() => shownStream && media?.PlaybackSession.Position.TotalSeconds > 4);
            await Task.Delay(160);
            EndPlayback();
            if (i % 5 == 0)
                LogResources("Playback end " + i);
            await Task.Delay(250);
        }
        await Task.Delay(30000);
        AssertQA(media == null && source == null && nativeView == null && mini == null && positionTimer == null && web == null && now == null, $"no active renderer or timer after {sessions} sessions");
        AssertQA(verifiedFile == null && cache.TransferLimitMiBs == prefs.LimitMiBs && liveDelay == null &&
            !standby.Occupied && samples.Count <= 60, "no retained lease, throttle, delayed work or excess timing samples");
        LogResources("After 30s idle");
        if (extended) await Measure("IdleAfterSessions", 15);
    }

    async Task TestLists()
    {
        StartLog("Static feed");
        var sample = List.Items;
        AssertQA(sample.Count > 1, "home source data");
        List.Items = Enumerable.Range(0, 1000).Select(n => sample[n % sample.Count] with { Id = "test" + n }).ToList();
        ApplyFeed(false);
        await Task.Delay(26000);
        await Measure("Home1000", 60);
        AssertQA(web == null && media == null, "no media player on home");
        Navigate(PageId.Live);
        await Until(() => !fetching, 26000);
        AssertQA(List.Items.Count > 0, "rooms online");
        await Task.Delay(26000);
        await Measure("Rooms", 60);
        AssertQA(web == null && media == null, "no media player on rooms");
    }
    async Task LongerPlayback()
    {
        StartLog("Continuous live player");
        Navigate(PageId.Live);
        await Until(() => !fetching, 25000);
        AssertQA(List.Items.Count > 0, "rooms loaded");
        OpenItem(List.Items.First(t => t.EmbedAllowed && t.OnAir != false));
        await Until(() => shownStream || playerWork == null, 30000);
        AssertQA(shownStream, "live host ready");
        var original = web!;
        int id = generation;
        await Measure("Live", 45);
        if (!minimal)
            ToggleMinimal();
        await Measure("Minimal", 45);
        ToggleMini();
        ((OverlappedPresenter)AppWindow.Presenter).Minimize();
        await Measure("Mini", 45);
        AssertQA(AbovePeer(mini!.Hwnd) && mini.IsTopmost && mini.Independent, "desktop mini remains above peer");
        await CheckMotion("end of mini phase");
        RestoreMain();
        AssertQA(web == original && generation == id, "same player and sequence across all phases");
        EndPlayback();
        await Task.Delay(26000);
        await Measure("Released", 10, true);
    }
}
#endif
