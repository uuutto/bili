using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bili.Core;

public sealed class CatalogError(string message, bool limited = false, bool sessionExpired = false) : Exception(message)
{
    public bool RateLimited { get; } = limited;
    public bool SessionExpired { get; } = sessionExpired;
}

internal static class Fields
{
    public static JsonElement At(this JsonElement j, string key) => j.ValueKind == JsonValueKind.Object && j.TryGetProperty(key, out var v) ? v : default;
    public static string Text(this JsonElement j, params string[] names)
    {
        foreach (var k in names)
        {
            var q = j.At(k);
            if (q.ValueKind is JsonValueKind.String or JsonValueKind.Number && !string.IsNullOrWhiteSpace(q.ToString()))
                return q.ToString();
        }
        return "";
    }
    public static long Long(this JsonElement j, params string[] names)
    {
        string str = j.Text(names);
        return long.TryParse(str, out long v) ? v : 0;
    }
    public static int Int(this JsonElement j, params string[] names) => (int)Math.Clamp(j.Long(names), int.MinValue, int.MaxValue);
    public static IEnumerable<JsonElement> Rows(this JsonElement j) => j.ValueKind == JsonValueKind.Array ? j.EnumerateArray() : [];
}

public sealed record BrowseResult(List<Item> Items, bool More);
public sealed record Topic(string Label, int Rid, string? Query = null, string? Channel = null)
{
    public string? PageUrl(int page = 1, bool live = false) => Channel != null ? $"https://www.bilibili.com/c/{Uri.EscapeDataString(Channel)}/" :
        Query == null ? null : "https://search.bilibili.com/" + (live ? "live" : "video") + "?keyword=" + Uri.EscapeDataString(Query) + (page == 1 ? "" : $"&page={page}");
}
public sealed partial class Catalog
{
    internal const string ClientAgent = "bili/0.4 (Windows; personal desktop app)";
    public static readonly Topic[] VideoTopics = [new("全部", 0), new("科技", 188, Channel: "tech"), new("游戏", 4, Channel: "game"),
        new("音乐", 3, Channel: "music"), new("生活", 160, Channel: "life_joy"), new("美食", 211, Channel: "food"),
        new("旅行", 0, Channel: "travel"), new("影像", 0, "摄影")];
    public static readonly Topic[] LiveTopics = [new("全部", 0), new("网游", 2), new("手游", 3), new("单机", 6), new("娱乐", 1), new("虚拟", 9), new("电台", 5), new("知识", 11)];
    readonly HttpClient http;
    readonly SemaphoreSlim feedGate = new(1, 1);
    readonly SemaphoreSlim playbackGate = new(1, 1);
    readonly SemaphoreSlim dispatch = new(1, 1);
    long lastDispatch;
    readonly ConcurrentDictionary<string, (DateTimeOffset Until, int Strikes)> cooldown = new();
    readonly TimeProvider clock;
    const string VideoApi = "https://api.bilibili.com";
    const string LiveApi = "https://api.live.bilibili.com";
    public Catalog(HttpClient client, TimeProvider? time = null)
    {
        http = client;
        clock = time ?? TimeProvider.System;
    }

    public static HttpClient CreateHttp() => new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxConnectionsPerServer = 5,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(22)
    };

    public static HttpRequestMessage Request(Uri uri, bool live = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.UserAgent.ParseAdd(ClientAgent);
        req.Headers.Referrer = new Uri(live ? "https://live.bilibili.com/" : "https://www.bilibili.com/");
        req.Headers.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9");
        return req;
    }

    int RemainingDelay()
    {
        long last = Volatile.Read(ref lastDispatch);
        return last == 0 ? 0 : (int)Math.Ceiling(Math.Max(0, 400 - Stopwatch.GetElapsedTime(last).TotalMilliseconds));
    }

    async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool playback, CancellationToken token)
    {
        // Leave the next dispatch slot available to a click. Each list waits
        // outside the gate at most once, then queues even under repeated clicks.
        int delay = RemainingDelay();
        if (!playback && delay > 0)
            await Task.Delay(delay, token).ConfigureAwait(false);
        await dispatch.WaitAsync(token).ConfigureAwait(false);
        Task<HttpResponseMessage> response;
        try
        {
            while ((delay = RemainingDelay()) > 0)
                await Task.Delay(delay, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            response = http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            Volatile.Write(ref lastDispatch, Stopwatch.GetTimestamp());
        }
        finally { dispatch.Release(); }
        // Slow responses hold only their own lane. Both lanes share the same
        // start interval, and neither aborts or reissues an in-flight request.
        return await response.ConfigureAwait(false);
    }

    async Task<T> ReadAsync<T>(string url, CancellationToken token, Func<byte[], T> parse, string scope = "", bool playback = false)
    {
        var uri = new Uri(url);
        string key = uri.GetLeftPart(UriPartial.Path) + scope;
        var gate = playback ? playbackGate : feedGate;
        await gate.WaitAsync(token).ConfigureAwait(false);
        bool attempted = false;
        DateTimeOffset? retryAt = null;
        try
        {
            var now = clock.GetUtcNow();
            if (cooldown.TryGetValue(key, out var limit) && limit.Until > now)
                throw new CatalogError($"请求暂时受限，请在 {Math.Ceiling((limit.Until - now).TotalSeconds)} 秒后再试。", true);
            attempted = true;
            using var req = Request(uri, url.StartsWith(LiveApi, StringComparison.Ordinal));
            using var response = await SendAsync(req, playback, token).ConfigureAwait(false);
            if ((int)response.StatusCode is 403 or 412 or 429)
            {
                var retry = response.Headers.RetryAfter;
                retryAt = retry?.Date ?? (retry?.Delta is { } delay ? clock.GetUtcNow().Add(delay) : null);
                throw new CatalogError("平台暂时限制了此请求，请稍后再试。", true);
            }
            if (!response.IsSuccessStatusCode)
                throw new CatalogError($"暂时无法读取内容（HTTP {(int)response.StatusCode}）。");
            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, token).ConfigureAwait(false);
            var result = parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            cooldown.TryRemove(key, out _);
            return result;
        }
        catch (CatalogError e) when (e.RateLimited)
        {
            if (attempted)
            {
                var now = clock.GetUtcNow();
                int strikes = cooldown.TryGetValue(key, out var last) && now - last.Until < TimeSpan.FromMinutes(15)
                    ? Math.Min(4, last.Strikes + 1) : 1;
                var until = now.AddMinutes(1 << (strikes - 1));
                if (retryAt > until) until = retryAt.Value;
                cooldown[key] = (until, strikes);
            }
            throw;
        }
        catch (JsonException) { throw new CatalogError("来源数据暂时无法解析。"); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new CatalogError("连接超时，请检查网络。"); }
        catch (HttpRequestException) { throw new CatalogError("网络连接失败，请稍后重试。"); }
        finally { gate.Release(); }
    }

    Task<JsonElement> JsonAsync(string url, CancellationToken token, string scope = "", bool playback = false) =>
        ReadAsync(url, token, bytes => JsonPayload(bytes), scope, playback);

    static JsonElement JsonPayload(ReadOnlyMemory<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if (root.At("code").ValueKind != JsonValueKind.Number)
            throw new CatalogError("来源没有返回可识别的数据。");
        int code = root.Int("code");
        if (code is -352 or -412 or -509 or -403)
            throw new CatalogError("平台暂时限制访问，请稍后重试或在 B 站打开。", true);
        if (code != 0)
            throw new CatalogError(code is -404 or 19002003 or 100001 ? "该内容不存在或暂时不可见。" : $"该请求当前不可用（{code}）。");
        return root.At("data").Clone();
    }

    public async Task<Target?> ResolveShortLinkAsync(string raw, CancellationToken ct)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || !Address.IsBili(u) || u.IdnHost != "b23.tv")
            return null;
        for (int i = 0; i < 3; i++)
        {
            using var request = Request(new UriBuilder(u) { Scheme = "https", Port = -1 }.Uri);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.Headers.Location is not { } location || !Uri.TryCreate(u, location, out u) || !Address.IsBili(u))
                return null;
            if (Address.TryParse(u.AbsoluteUri, false, out var target))
                return target;
            if (u.IdnHost != "b23.tv")
                return null;
        }
        return null;
    }

    public async Task<BrowseResult> VideosAsync(Topic topic, string query, int page, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(query))
            topic = new Topic("视频", 0, query.Trim());
        if (topic.PageUrl(page) is string channel)
            return await ReadAsync(channel, ct, bytes => ChannelPage.Read(bytes, topic, page)).ConfigureAwait(false);
        var data = await JsonAsync($"{VideoApi}/x/web-interface/popular?pn={page}&ps=24", ct).ConfigureAwait(false);
        var list = data.At("list").Rows().Select(ParseVideo).OfType<Item>().DistinctBy(x => x.Key).ToList();
        return new(list, list.Count > 0 && data.At("no_more").ValueKind != JsonValueKind.True);
    }

    public async Task<BrowseResult> PopularAsync(int tab, int page, CancellationToken ct)
    {
        if (tab == 0 && page >= 1)
            return await VideosAsync(VideoTopics[0], "", page, ct).ConfigureAwait(false);
        if (tab != 1 || page != 1)
            throw new ArgumentOutOfRangeException(nameof(tab));
        var data = await JsonAsync($"{VideoApi}/x/web-interface/popular/precious", ct).ConfigureAwait(false);
        return Chart(data, false);
    }

    public static BrowseResult ParseRanking(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 2 or > 8 * 1024 * 1024)
            throw new CatalogError("榜单数据不完整，请稍后刷新。");
        try
        {
            return Chart(JsonPayload(bytes), true);
        }
        catch (JsonException) { throw new CatalogError("暂时无法读取榜单，请稍后刷新。"); }
    }

    static BrowseResult Chart(JsonElement data, bool ranked)
    {
        var items = new List<Item>();
        var seen = new HashSet<string>();
        int position = 0;
        foreach (var row in data.At("list").Rows())
        {
            position++;
            if (ParseVideo(row) is not { } video || !seen.Add(video.Key))
                continue;
            items.Add(ranked ? video with
            {
                Rank = position
            } : video);
        }
        if (items.Count == 0)
            throw new CatalogError("暂时没有收到有效的榜单内容，请稍后刷新。");
        return new(items, false);
    }

    public async Task<BrowseResult> RoomsAsync(Topic topic, string query, int page, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(query))
        {
            var keyword = new Topic("直播", 0, query.Trim());
            return await ReadAsync(keyword.PageUrl(page, live: true)!, ct, bytes => ChannelPage.Read(bytes, keyword, page, live: true)).ConfigureAwait(false);
        }
        string url = $"{LiveApi}/room/v3/area/getRoomList?parent_area_id={topic.Rid}&area_id=0&page={page}&page_size=24";
        // The online-games area can return a successful but empty default
        // ranking while its viewer-count ordered directory has live rooms.
        if (topic.Rid == 2)
            url += "&sort_type=online";
        var data = await JsonAsync(url, ct, "#area" + topic.Rid).ConfigureAwait(false);
        var list = data.At("list").Rows().Select(j => ParseRoom(j)).OfType<Item>().DistinctBy(x => x.Key).ToList();
        return new(list, list.Count > 0 && data.Int("count") > page * 24);
    }

    public async Task<Item> DetailAsync(Target request, Item? previous, CancellationToken ct, bool background = false)
    {
        if (request.Kind == MediaKind.Live && Address.Room(request.Id))
        {
            var r = await JsonAsync($"{LiveApi}/room/v1/Room/get_info?room_id={request.Id}", ct, playback: true).ConfigureAwait(false);
            return ParseRoom(r, previous) ?? throw new CatalogError("没有找到这个直播间。");
        }
        var id = request.Id;
        if (!Address.Bv(id) && !Address.Av(id))
            throw new CatalogError("请输入完整 BV 号或视频链接。");
        var parameter = Address.Bv(id) ? "bvid=" + id : "aid=" + id[2..];
        var data = await JsonAsync($"{VideoApi}/x/web-interface/view?{parameter}", ct, playback: !background).ConfigureAwait(false);
        var item = ParseVideo(data) ?? throw new CatalogError("没有找到这个视频。");
        if (item.Parts.Length > 0 && !item.Parts.Any(x => x.Number == request.Page))
            throw new CatalogError("此分 P 不存在，请检查链接。");
        return item.AtPage(request.Page) with { Collection = Series.Parse(data, item) };
    }

    [GeneratedRegex("<[^>]{0,800}>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();
    public static string Clean(string s, int max = 180)
    {
        var t = WebUtility.HtmlDecode(Tags().Replace(s, "")).Replace('\0', ' ').Trim();
        return t.Length <= max ? t : t[..(char.IsHighSurrogate(t[max - 1]) ? max - 1 : max)];
    }
    internal static int Duration(string t)
    {
        long n = 0;
        foreach (var part in t.Split(':'))
        {
            if (!int.TryParse(part, out var x) || x < 0)
                return 0;
            n = Math.Min(604800, n * 60 + x);
        }
        return (int)n;
    }
    public static Item? ParseVideo(JsonElement j)
    {
        string id = j.Text("bvid"), title = Clean(j.Text("title"));
        if (!Address.Bv(id) || title == "")
            return null;
        var owner = j.At("owner");
        var stat = j.At("stat");
        var rights = j.At("rights");
        var parts = j.At("pages").Rows().Select(p => new Part(p.Int("page"), p.Long("cid"), Clean(p.Text("part")), p.Int("duration"))).Where(p => p.Number > 0).ToArray();
        string author = owner.Text("name");
        string reason = j.At("rcmd_reason").Text("content");
        return new Item
        {
            Id = id,
            Kind = MediaKind.Video,
            Title = title,
            Author = Clean(author != "" ? author : j.Text("author"), 70),
            Aid = j.Long("aid"),
            Copyright = j.Int("copyright"),
            AuthorId = owner.Long("mid") > 0 ? owner.Long("mid") : j.Long("mid"),
            Section = Clean(j.Text("tname", "typename", "cate_name"), 36),
            Views = stat.Int("view") > 0 ? stat.Long("view") : j.Long("play"),
            Duration = parts.Length > 0 ? parts[0].Duration : Duration(j.Text("duration")),
            Created = j.Long("pubdate"),
            Cover = Address.Image(j.Text("pic", "cover")),
            Description = Clean(j.Text("desc", "description"), 1300),
            Parts = parts,
            Promotion = j.Int("is_ad") == 1 || j.At("is_ad").ValueKind == JsonValueKind.True || reason is "广告" or "推广" or "商业推广" || j.Text("badge") is "广告" or "推广",
            Partnership = j.Int("is_commercial") == 1 || j.Text("badge") is "商业合作" or "品牌合作",
            EmbedAllowed = rights.Int("no_share") != 1 && j.Int("is_upower_exclusive") != 1 && j.Int("is_charge_video") != 1 && rights.Int("pay") != 1 && rights.Int("ugc_pay") != 1
        };
    }

    public static Item? ParseRoom(JsonElement j, Item? previous = null)
    {
        string id = j.Text("roomid", "room_id");
        if (!Address.Room(id))
            return null;
        var title = Clean(j.Text("title"));
        var author = Clean(j.Text("uname", "author"), 50);
        string cover = new[] { "user_cover", "room_cover", "cover", "keyframe", "system_cover", "pic", "face" }.Select(k => Address.Image(j.Text(k))).FirstOrDefault(u => u.Length > 0) ?? "";
        var section = Clean(j.Text("area_v2_name", "area_name_v2", "area_name", "cate_name", "area", "parent_area_name", "parent_name"), 30);
        var uid = j.Long("uid", "mid");
        return new Item
        {
            Kind = MediaKind.Live,
            Id = id,
            AuthorId = uid,
            Title = title.Length > 0 ? title : previous?.Title ?? "直播间 " + id,
            Author = author != "" ? author : previous?.Author ?? (uid > 0 ? "UID " + uid : "房间 " + id),
            Section = section != "" ? section : previous?.Section ?? "直播",
            Views = j.Long("online"),
            Cover = cover != "" ? cover : previous?.Cover ?? "",
            OnAir = j.At("live_status").ValueKind == JsonValueKind.Undefined || j.Int("live_status") == 1,
            Description = Clean(j.Text("description", "desc"), 1000)
        };
    }
}
