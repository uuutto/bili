namespace Bili.Desktop;

internal sealed partial class Shell
{
    NativePlayback? nativeStream;
    string? nativeProfile;

    async Task PrepareNativeVideo(Task<Item> details, PlayTiming sample, CancellationToken token)
    {
        NativeVideo? stream = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var context = await ResolvePlaybackContextAsync(timeout.Token);
#if BILI_QA
            context = qaNativeContext ?? context;
#endif
            nativeProfile = context.Profile;
            var preferred = prefs.PreferredQuality;
            var dash = context.Guest
                ? await catalog.GuestDashAsync(await details, preferred, timeout.Token)
                : await context.DashAsync(Handle, catalog, details, preferred, timeout.Token);
            token.ThrowIfCancellationRequested();
            if (dash != null)
            {
                var playback = await NativePlayback.OpenAsync(dash, context.Profile, timeout.Token, token);
                if (token.IsCancellationRequested) { playback.Dispose(); return; }
                nativeStream = playback;
            }
            else
            {
                if (!context.Guest) return;
                stream = await catalog.NativeAsync(await details, timeout.Token, token);
                token.ThrowIfCancellationRequested();
                if (stream == null) return;
                nativeStream = new NativePlayback(stream);
                stream = null;
            }
            sample.Mode = "原生点播";
            sample.Navigation = sample.Elapsed;
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is CatalogError or IOException or HttpRequestException or InvalidOperationException or OperationCanceledException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            // Use the official page for unsupported media and site prompts.
        }
        finally
        {
            stream?.Dispose();
            if (!token.IsCancellationRequested && nativeStream == null) nativeProfile = null;
        }
    }

    async Task GuardNativeStartup(int seq, CancellationToken token)
    {
        try { await Task.Delay(8000, token); }
        catch (OperationCanceledException) { return; }
        if (!closing && seq == generation && nativeStream != null && !shownStream)
            SwitchToOfficial(true);
    }

    void SwitchToOfficial(bool failed = false)
    {
        if (now == null || nativeStream == null || closing) return;
        int resume = RetryPosition();
        if (modal) { FailPlayback("原生点播中断，请关闭对话框后重试。"); return; }
        OpenItem(now, resume, keepWindow:true, later:laterSource, forceWeb:true);
        if (failed) Toast("此视频暂时无法原生播放，已切换到官方播放器");
    }
}
