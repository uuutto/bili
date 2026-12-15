using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Bili.Core;

internal static partial class Test
{
    sealed class CatalogProbe : HttpMessageHandler
    {
        internal readonly List<(string Path, long Start)> Calls = [];
        internal Func<string, CancellationToken, Task>? Hold;
        internal bool RateLimitVideo;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string kind = request.RequestUri!.AbsolutePath.Split('/')[^1];
            lock (Calls)
                Calls.Add((kind, Stopwatch.GetTimestamp()));
            if (Hold != null)
                await Hold(kind, token);
            if (kind == "view" && RateLimitVideo)
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2)) }
                };
            var data = kind switch
            {
                "view" => """{"bvid":"BV1xx411c7mD","title":"clip"}""",
                "get_info" => """{"room_id":61,"title":"room","live_status":1}""",
                "popular" => """{"list":[]}""",
                _ => throw new InvalidOperationException("Unexpected request " + kind)
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"code\":0,\"data\":" + data + "}") };
        }
    }

    static async Task CatalogPriorityTest()
    {
        var probe = new CatalogProbe();
        using var http = new HttpClient(probe);
        var catalog = new Catalog(http);
        var clip = new Target(MediaKind.Video, video.Id);
        var room = new Target(MediaKind.Live, "61");
        Task Browse(int page, CancellationToken ct = default) => catalog.VideosAsync(Catalog.VideoTopics[0], "", page, ct);
        Task Play(Target media, CancellationToken ct = default) => catalog.DetailAsync(media, null, ct);
        await Browse(1);
        // Both requests arrive during the same pacing interval, in this order.
        var page = Browse(2);
        var movie = Play(clip);
        await Task.WhenAll(page, movie);
        Check(probe.Calls.Select(x => x.Path).SequenceEqual(["popular", "view", "popular"]),
            "playback takes the next dispatch slot ahead of a waiting feed");

        // A live detail request is also prioritized. A backlog of later clicks
        // must not postpone this same page indefinitely.
        await Task.WhenAll(Browse(3), Play(room), Play(clip), Play(clip));
        Check(probe.Calls.Count == 7 && probe.Calls[3].Path == "get_info" &&
            probe.Calls[4..6].Any(x => x.Path == "popular"), "live details take priority without starving the list");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.Hold = (kind, ct) =>
        {
            if (kind != "popular")
                return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        };
        var slow = Browse(4);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cancel = new CancellationTokenSource();
            var anotherPage = Browse(5, cancel.Token);
            var abandoned = Play(room, cancel.Token);
            cancel.Cancel();
            await Throws<OperationCanceledException>(() => anotherPage, "a queued page cancels without being sent");
            await Throws<OperationCanceledException>(() => abandoned, "an abandoned detail releases its waiting slot");
            await Play(clip).WaitAsync(TimeSpan.FromSeconds(5));
            Check(!slow.IsCompleted && probe.Calls.Count == 9 && probe.Calls[^1].Path == "view",
                "a slow page cannot block playback and is not aborted or retried");
        }
        finally
        {
            release.TrySetResult();
            await slow;
        }

        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.Hold = (kind, ct) =>
        {
            if (kind != "view")
                return Task.CompletedTask;
            playing.TrySetResult();
            return Task.Delay(Timeout.Infinite, ct);
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var oldVideo = Play(clip, stop.Token);
        try
        {
            await playing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var waitingRoom = Play(room);
            await Browse(6).WaitAsync(TimeSpan.FromSeconds(5));
            Check(!oldVideo.IsCompleted && !waitingRoom.IsCompleted && probe.Calls.Count == 11 &&
                probe.Calls[^1].Path == "popular", "only one detail can be active while a feed still advances");
            stop.Cancel();
            await Throws<OperationCanceledException>(() => oldVideo, "in-flight playback cancellation reaches the transport");
            await waitingRoom.WaitAsync(TimeSpan.FromSeconds(5));
            Check(probe.Calls.Count == 12 && probe.Calls[^1].Path == "get_info",
                "the next playback starts once after cancellation");
        }
        finally { stop.Cancel(); }
        probe.Hold = null;
        probe.RateLimitVideo = true;
        await Throws<CatalogError>(() => Play(clip), "playback honors an HTTP 429 response");
        probe.RateLimitVideo = false;
        await Throws<CatalogError>(() => Play(clip), "playback honors the existing Retry-After window");
        await Play(room);
        Check(probe.Calls.Count == 14 && probe.Calls[^1].Path == "get_info",
            "blocked video requests stay local and live detail remains available");
        Check(probe.Calls.Zip(probe.Calls.Skip(1)).All(pair =>
            Stopwatch.GetElapsedTime(pair.First.Start, pair.Second.Start).TotalMilliseconds >= 400),
            "both lanes respect the same 400 ms dispatch interval");
    }
}
