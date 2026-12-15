using System.Diagnostics;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    long startupMs, lastReadyMs;
    sealed class PlayTiming(long start)
    {
        internal long Elapsed => Math.Max(0, Environment.TickCount64 - start);
        internal long Controller = -1, Details = -1, Navigation = -1, Dom = -1, Frame = -1, Motion = -1, Ready = -1, Visible = -1;
        internal string Kind = "", Mode = "冷启动";
    }
    PlayTiming timing = new(0);
    readonly Queue<PlayTiming> samples = new();

    static string Ms(long n) => n >= 0 ? n + " ms" : "—";
    static string Distribution(IEnumerable<long> values)
    {
        var data = values.Where(n => n >= 0).Order().ToArray();
        if (data.Length == 0) return "暂无数据";
        var middle = (data[(data.Length - 1) / 2] + data[data.Length / 2]) / 2d;
        return $"{middle:0} / {data[(int)Math.Ceiling(.95 * data.Length)-1]} ms · {data.Length} 次";
    }
    int readyCount, preparedHits;
    string lastSource = "";

    void MeasureStartup(object sender, RoutedEventArgs args)
    {
        root.Loaded -= MeasureStartup;
        using var app = Process.GetCurrentProcess();
        startupMs = Math.Max(0, (long)(DateTime.Now - app.StartTime).TotalMilliseconds);
    }

    void RecordReady()
    {
        // A submitted picture may still be waiting on another media track.
        // Keep network thumbnails deferred until the VOD clock actually moves.
        if (playingFromCache || now?.Kind != MediaKind.Video) covers.PrioritizePlayback(false);
        if (timing.Ready >= 0) return;
        lastReadyMs = timing.Ready = timing.Elapsed;
        readyCount++;
        samples.Enqueue(timing);
        if (samples.Count > 60) samples.Dequeue();
        lastSource = timing.Kind = playingFromCache ? "离线缓存" : now?.Kind == MediaKind.File ? "本机视频" : now?.IsLive == true ? "直播" : "在线点播";
    }

    Task ShowPerformance()
    {
        var rows = Stack(10);
        void Row(string name, string value) => rows.Children.Add(Split(Text(name, 14, Subtle), Text(value, 14, Body, true)));
        using var app = Process.GetCurrentProcess();
        long browser = 0;
        bool partial = false;
        var ids = new HashSet<int>();
        try
        {
            if (web != null) ids.UnionWith(web.ProcessIds());
            if (standby.ParkedEnvironment is { } env)
                foreach (var info in env.GetProcessInfos()) ids.Add((int)info.ProcessId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or NotImplementedException) { partial = true; }
        ids.Remove(app.Id);
        foreach (int id in ids)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                browser += process.WorkingSet64;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { partial = true; }
        }
        Row("主窗口载入", $"{startupMs} ms");
        Row("最近播放就绪", readyCount > 0 ? $"{lastSource} · {lastReadyMs} ms" : "暂无记录");
        if (samples.LastOrDefault() is { } last)
        {
            if (last.Kind == "在线点播")
            {
                Row("点播方式", last.Mode);
                if (last.Mode == "原生点播")
                {
                    Row("视频资料 / 播放源就绪", $"{Ms(last.Details)} / {Ms(last.Navigation)}");
                    Row("系统媒体打开", Ms(last.Ready));
                }
                else
                {
                    Row("播放器准备 / 视频资料", $"{Ms(last.Controller)} / {Ms(last.Details)}");
                    Row("发起导航 / 网页结构就绪", $"{Ms(last.Navigation)} / {Ms(last.Dom)}");
                    Row("首帧回调 / 播放器显示", $"{Ms(last.Frame)} / {Ms(last.Visible)}");
                }
                Row("播放进度首次前进", Ms(last.Motion));
            }
            rows.Children.Add(Rule());
            rows.Children.Add(Text("最近 60 次 · 中位数 / P95", 14, Body, true));
            foreach (var group in samples.GroupBy(t => t.Kind == "在线点播" ? t.Mode : t.Kind))
                Row(group.Key + "就绪", Distribution(group.Select(t => t.Ready)));
            Row("点播首帧回调", Distribution(samples.Where(t => t.Kind == "在线点播").Select(t => t.Frame)));
            rows.Children.Add(Rule());
        }
        Row("播放器复用 / 预热命中", $"{standby.Reused} / {standby.Warmed} 次");
        Row("备用播放器", standby.Occupied ? $"剩余 {standby.SecondsLeft} 秒" : "未保留");
        Row("下一条资料命中", $"{preparedHits} 次");
        Row("离线校验 / 复用", $"{cache.VerificationPasses} / {cache.VerificationJoins} 次");
        Row("封面磁盘命中", covers.Reads > 0 ? $"{covers.Hits} / {covers.Reads} · {(double)covers.Hits / covers.Reads:P0}" : "暂无记录");
        Row("合并封面请求", $"{covers.Joined} 次");
        Row("封面内存命中", $"{decodedCovers.Hits} / {decodedCovers.Hits + decodedCovers.Misses} · 合并解码 {joinedDecodes} 次");
        Row("封面像素缓存估算", $"{Display.Bytes(decodedCovers.Bytes)} / {Display.Bytes(DecodedBudget)}");
        rows.Children.Add(Rule());
        Row("主进程工作集", Display.Bytes(app.WorkingSet64));
        Row("播放器工作集", Display.Bytes(browser) + (partial ? "（部分）" : ""));
        Row("内存策略", memoryTight ? "降低预载" : "常规");
        rows.Children.Add(Text("计时均从点击开始，各阶段可能并行。首帧回调反映视频帧提交，屏幕显示可能稍晚。缺失显示为 —。仅记录本次运行，内存为当前快照。", 12, Subtle, false, 6));
        return Dialog("性能诊断", new ScrollViewer { Content = rows, MaxHeight = 490, Padding = new Thickness(0,0,12,0) }, close: "关闭");
    }
}
