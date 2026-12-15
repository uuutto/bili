using System.Diagnostics;
using Bili.Core;

internal static partial class Test
{
    static async Task CoverPlaybackPriority(byte[] image)
    {
        using var server = new PreviewStub(image);
        using var http = new HttpClient(server);
        server.Ready.SetResult();
        var service = new CoverService(http, folder);
        const string prefix = "https://i0.hdslb.com/";
        const string hit = prefix + "priority-hit.jpg";
        await File.WriteAllBytesAsync(service.CachePath(hit), image);
        service.PrioritizePlayback(true);
        using var cancel = new CancellationTokenSource();
        var canceled = service.PreviewAsync(prefix + "canceled.jpg", cancel.Token);
        var pending = Enumerable.Range(0, 5).Select(i =>
            service.PreviewAsync(prefix + "deferred" + i + ".jpg", default, i == 0)).ToArray();
        cancel.Cancel();
        await Throws<OperationCanceledException>(() => canceled, "a deferred thumbnail can be canceled");
        var cached = await service.PreviewAsync(hit, default).WaitAsync(TimeSpan.FromSeconds(1));
        Check(cached != null && service.Hits == 1 && server.Count == 0, "playback allows disk hits while blocking network previews");
        await Task.Delay(1700);
        Check(server.Count == 0, "all five network slots still yield beyond the old 1.4s startup window");
        service.PrioritizePlayback(false);
        var results = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(1));
        Check(server.Count == 5 && results.All(x => x != null), "playback releases deferred thumbnails without restarting a canceled request");
    }

    // Overlap the real five-second deadline with the catalog tests. The fake
    // transport never writes files or touches the shared test counter.
    static async Task<TimeSpan> CoverPriorityDeadline(byte[] image)
    {
        using var server = new PreviewStub(image);
        using var http = new HttpClient(server);
        server.Ready.SetResult();
        var service = new CoverService(http, folder);
        service.PrioritizePlayback(true);
        var pending = service.PreviewAsync("https://i0.hdslb.com/deadline.jpg", default, true);
        await Task.Delay(700);
        var elapsed = Stopwatch.StartNew();
        service.PrioritizePlayback(true);
        await pending.WaitAsync(TimeSpan.FromSeconds(7));
        return elapsed.Elapsed;
    }
}
