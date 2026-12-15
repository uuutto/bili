#if BILI_QA
using System.Diagnostics;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    [StructLayout(LayoutKind.Sequential)]
    struct Memory
    {
        public uint cb, pageFaults;
        public nuint peakResident, resident, peakPaged, paged, peakNonPaged, nonPaged, pageFile, peakPageFile;
        public nuint commit, privateResident;
        public ulong sharedCommit;
    }
    [DllImport("psapi.dll", SetLastError = true)]
    static extern bool GetProcessMemoryInfo(nint process, ref Memory counters, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint FindWindow(string? cls, string title);
    [DllImport("user32.dll")]
    static extern nint GetWindow(nint hwnd, int direction);

    static bool AbovePeer(nint top)
    {
        var peer = FindWindow(null, Environment.GetEnvironmentVariable("BILI_TEST_DESKTOP")!);
        if (peer == 0)
            return false;
        // GW_HWNDNEXT walks down the current desktop's z-order.
        for (int i = 0; i < 128 && top != 0; i++)
        {
            top = GetWindow(top, 2);
            if (top == peer)
                return true;
        }
        return false;
    }
    async Task<double> FramePosition()
    {
        if (web == null)
            return -1;
        try
        {
            using var json = JsonDocument.Parse(await web.StateAsync());
            if (json.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var video in json.RootElement.EnumerateArray())
                    if (video[1].GetInt32() > 0 && video[2].GetInt32() > 0 && !video[3].GetBoolean() && video[4].GetInt32() >= 2)
                        return video[0].GetDouble();
        }
        catch (JsonException) { }
        return -1;
    }
    async Task CheckMotion(string label)
    {
        var initial = await FramePosition();
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(550);
            var next = await FramePosition();
            if (initial < 0 || next < initial)
                initial = next;
            if (initial >= 0 && next > initial + 0.9)
            {
                LogTest(FormattableString.Invariant($"Clock {initial:0.00} -> {next:0.00}"));
                AssertQA(true, "playback moving " + label);
                return;
            }
        }
        if (web?.PromptVisible == true)
            LogTest("Playback is waiting on the official provider prompt");
        throw new Exception("No measurable playback progress " + label);
    }
    readonly record struct Reading(long Cpu, long Resident, long Private, long Commit);
    readonly HashSet<int> sampledProcesses = new();
    Dictionary<int, Reading> Snapshot(bool old)
    {
        var ids = new HashSet<int> { Environment.ProcessId };
        if (web != null)
            ids.UnionWith(web.ProcessIds());
        if (old)
            ids.UnionWith(sampledProcesses);
        sampledProcesses.UnionWith(ids);
        var samples = new Dictionary<int, Reading>();
        foreach (int pid in ids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (pid != Environment.ProcessId && process.ProcessName != "msedgewebview2")
                    continue;
                var info = new Memory { cb = (uint)Marshal.SizeOf<Memory>() };
                if (!GetProcessMemoryInfo(process.Handle, ref info, info.cb) || info.privateResident == 0)
                {
                    if (pid == Environment.ProcessId)
                        throw new Exception("Process private working set unavailable");
                    continue;
                }
                samples[pid] = new Reading(process.TotalProcessorTime.Ticks, (long)info.resident, (long)info.privateResident, (long)info.commit);
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        return samples;
    }
    async Task Measure(string phase, int seconds = 12, bool old = false)
    {
        await Task.Delay(4200);
        if (web != null)
            await CheckMotion(phase);
        var last = Snapshot(old);
        var timer = Stopwatch.StartNew();
        var rss = new List<double>();
        var priv = new List<double>();
        var cpu = new List<double>();
        double at = 0;
        const double mb = 1024d * 1024;
        for (int i = 0; i < seconds; i++)
        {
            await Task.Delay(1000);
            var now = Snapshot(old);
            double elapsed = timer.Elapsed.TotalSeconds;
            double delta = now.Sum(it => last.TryGetValue(it.Key, out var prev) ? Math.Max(0L, it.Value.Cpu - prev.Cpu) : 0);
            cpu.Add(delta / TimeSpan.TicksPerSecond / (elapsed - at) / Environment.ProcessorCount * 100);
            rss.Add(now.Values.Sum(x => x.Resident) / mb);
            priv.Add(now.Values.Sum(x => x.Private) / mb);
            at = elapsed;
            last = now;
            File.AppendAllText(Path.Combine(ResultDir, "samples.csv"), FormattableString.Invariant($"{phase},{i + 1},{now.Count},{cpu.Last():F3},{priv.Last():F2},{rss.Last():F2},{now.Values.Sum(x => x.Commit) / mb:F2}\n"));
        }
        AssertQA(last.ContainsKey(Environment.ProcessId) && priv.Min() > 1, "process accounting " + phase);
        if (web != null)
            AssertQA(last.Count >= 3, "browser subprocesses included " + phase);
        LogTest(FormattableString.Invariant($"{phase} {at:F1}s n={last.Count} CPU={cpu.Average():F2}% PrivateWS={priv.Average():F1} MiB Peak={priv.Max():F1} MiB WS={rss.Average():F1} MiB"));
        LogTest(FormattableString.Invariant($"Shell at end {last[Environment.ProcessId].Private / mb:F1} MiB, managed {GC.GetTotalMemory(false) / mb:F1} MiB"));
        if (web != null)
        {
            LogTest("Video end " + await web.StateAsync());
            var stats = await web.ProbePlayer("""
                (() => {
                  const v=document.querySelector('video,bwp-video'),q=v?.getVideoPlaybackQuality?.();
                  return {frames:q?.totalVideoFrames,dropped:q?.droppedVideoFrames,images:document.images.length,
                      dom:document.getElementsByTagName('*').length,heapMiB:Math.round(performance.memory?.usedJSHeapSize/1048576)};
                })()
                """);
            LogTest("Player counters " + stats);
        }
    }
    async Task Benchmark()
    {
        mutedForCheck = true;
        LogTest($"Benchmark on {Environment.OSVersion.Version}, {Environment.ProcessorCount} logical CPUs");
        File.WriteAllText(Path.Combine(ResultDir, "samples.csv"), "phase,sample,processes,cpu_pct,private_ws_mib,ws_mib,private_commit_mib\n");
        LogTest("Mode " + prefs.Performance + ", cover cache " + cards?.VerticalCacheLength);
        if (prefs.Performance == PerformanceMode.Economy)
            AssertQA(cards?.VerticalCacheLength == 0, "economy applied before the home page");
        await Measure("Home");
        OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "站内播放器资源测试" });
        await Until(() => shownStream || playerWork == null, 32000);
        AssertQA(shownStream && web != null, "official video plays in benchmark");
        await Measure("Video");
        await CheckMotion("end of video sampling");
        EndPlayback();
        await Measure("VideoReleased", 8, true);
        Navigate(PageId.Live);
        await Until(() => !fetching, 25000);
        if (List.Items.Count == 0)
            throw new Exception("No live entries");
        await Measure("Rooms");
        OpenItem(List.Items.First(x => x.EmbedAllowed && x.OnAir != false));
        await Until(() => shownStream || playerWork == null, 30000);
        AssertQA(shownStream, "live playback");
        await Measure("Live");
        if (!minimal)
            ToggleMinimal();
        await Measure("Minimal");
        ToggleMini();
        ((OverlappedPresenter)AppWindow.Presenter).Minimize();
        await Measure("Mini");
        RestoreMain();
        EndPlayback();
        await Measure("Released", 8, true);
    }
}
#endif
