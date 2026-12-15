using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Bili.Core;

public sealed partial class Catalog
{
    static Part? DashPart(Item video) =>
        video.Kind == MediaKind.Video && video.EmbedAllowed && Address.Bv(video.Id)
            ? video.Parts.FirstOrDefault(p => p.Number == video.Page && p.Cid > 0 && p.Duration > 0) : null;

    public static string? DashRequest(Item video) => DashPart(video) is { } part
        ? $"{VideoApi}/x/player/playurl?bvid={video.Id}&cid={part.Cid}&qn=80&fnval=16" : null;

    public async Task<DashVideo?> GuestDashAsync(Item video, int preferred, CancellationToken token)
    {
        if (DashRequest(video) is not { } url) return null;
        var data = await JsonAsync(url, token, playback:true).ConfigureAwait(false);
        return SelectDash(video, data, preferred);
    }

    // Account metadata belongs to a single request. Never share it via the public catalog cache.
    public DashVideo? ParseDash(Item video, ReadOnlyMemory<byte> json, int preferred)
    {
        if (json.Length is < 2 or > 1048576) return null;
        try { return SelectDash(video, JsonPayload(json), preferred); }
        catch (JsonException) { return null; }
    }

    DashVideo? SelectDash(Item item, JsonElement data, int preferred)
    {
        static bool Clear(JsonElement flag) => flag.ValueKind is JsonValueKind.Undefined or JsonValueKind.False ||
            flag.ToString() == "0";
        long ms = data.Long("timelength");
        if (DashPart(item) is not { } part || !Clear(data.At("is_preview")) || !Clear(data.At("is_drm")) ||
            ms <= 0 || Math.Abs(ms / 1000d - part.Duration) > 2) return null;

        var dash = data.At("dash");
        var videos = Tracks("video").OrderByDescending(t => t.Id).ThenByDescending(t => t.Bandwidth).ToArray();
        var audio = Tracks("audio").MaxBy(t => t.Bandwidth);
        if (audio == null || videos.Length == 0) return null;
        int[] choices = videos.Select(t => t.Id).Distinct().ToArray();
        int target = PlaybackPolicy.Quality(preferred == 0 ? -1 : preferred, choices);
        var video = videos.FirstOrDefault(t => t.Id == target) ?? videos[^1];
        return new DashVideo(http, video, audio, ms, choices);

        IEnumerable<DashTrack> Tracks(string type)
        {
            foreach (var row in dash.At(type).Rows().Take(64))
            {
                int id = row.Int("id"), rate = row.Int("bandwidth"), w = row.Int("width"), h = row.Int("height");
                string codec = row.Text("codecs");
                if (rate is <= 0 or > 100000000 || !Clear(row.At("is_drm"))) continue;
                if (type == "video")
                {
                    if (id is not (16 or 32 or 64 or 80) || w is <= 0 or > 4096 || h is <= 0 or > 4096 ||
                        codec.Length != 11 || !codec.StartsWith("avc1.", StringComparison.Ordinal) ||
                        !codec[5..].All(Uri.IsHexDigit)) continue;
                }
                else if (codec != "mp4a.40.2") continue;

                var segment = row.At("SegmentBase");
                if (segment.ValueKind != JsonValueKind.Object) segment = row.At("segment_base");
                var init = segment.Text("Initialization", "initialization").Split('-');
                var index = segment.Text("indexRange", "index_range").Split('-');
                if (init.Length != 2 || init[0] != "0" || !int.TryParse(init[1], out int end) || end is < 1 or > 524288 ||
                    index.Length != 2 || !int.TryParse(index[0], out int start) || start != end + 1 ||
                    !int.TryParse(index[1], out int last) || last < start || last > 1048575) continue;

                var url = row.At("backupUrl").Rows().Concat(row.At("backup_url").Rows())
                    .Take(16).Select(x => x.ToString()).Prepend(row.Text("baseUrl", "base_url"))
                    .FirstOrDefault(x => AllowedMedia(x, ".m4s"));
                if (url != null)
                    yield return new DashTrack(id, new Uri(url), codec, rate, w, h, start, last);
            }
        }
    }
}

internal sealed class DashTrack(int id, Uri location, string codec, int bitrate, int width, int height, int index, int last)
{
    public int Id => id;
    public int Bandwidth => bitrate;
    public Uri Location => location;
    public int HeaderLength => last + 1;
    public int Index => index;
    public string Representation(string kind)
    {
        var size = kind == "video" ? $"width=\"{width}\" height=\"{height}\"" : "";
        return $"""
            <AdaptationSet mimeType="{kind}/mp4" contentType="{kind}">
              <Representation id="{kind}" codecs="{codec}" bandwidth="{bitrate}" {size}>
                <BaseURL>https://media.invalid/{kind}.m4s</BaseURL>
                <SegmentBase indexRange="{index}-{last}"><Initialization range="0-{index-1}"/></SegmentBase>
              </Representation>
            </AdaptationSet>
            """;
    }
}

public sealed class DashVideo
{
    readonly HttpClient http;
    readonly DashTrack video, audio;
    public int Quality => video.Id;
    public IReadOnlyList<int> Choices { get; }
    public string Manifest { get; }

    internal DashVideo(HttpClient client, DashTrack picture, DashTrack sound, long ms, int[] choices)
    {
        http = client;
        video = picture;
        audio = sound;
        Choices = choices;
        // Only synthetic, non-routable URLs reach the OS. The download handler
        // maps each range to its own validated origin, without cookies.
        Manifest = FormattableString.Invariant($"""
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" profiles="urn:mpeg:dash:profile:isoff-on-demand:2011"
                 type="static" mediaPresentationDuration="PT{ms / 1000m:F3}S" minBufferTime="PT1S">
              <Period start="PT0S">{video.Representation("video")}{audio.Representation("audio")}</Period>
            </MPD>
            """);
    }

    public int HeaderLength(bool picture) => (picture ? video : audio).HeaderLength;

    // Optional read-ahead for a direct first media reference. Windows remains
    // authoritative for all ranges, including unusual or nested indexes.
    public (long From, int Length)? FirstRange(bool picture, ReadOnlySpan<byte> header)
    {
        var track = picture ? video : audio;
        if (header.Length != track.HeaderLength) return null;
        var box = header[track.Index..];
        if (box.Length < 44 || !box.Slice(4, 4).SequenceEqual("sidx"u8) || box[8] > 1) return null;
        int size = BinaryPrimitives.ReadInt32BigEndian(box);
        int table = box[8] == 0 ? 32 : 40;
        if (size < table + 12 || size > box.Length ||
            BinaryPrimitives.ReadUInt16BigEndian(box[(table - 2)..]) * 12 != size - table) return null;
        ulong offset = box[8] == 0 ? BinaryPrimitives.ReadUInt32BigEndian(box[24..])
            : BinaryPrimitives.ReadUInt64BigEndian(box[28..]);
        int length = BinaryPrimitives.ReadInt32BigEndian(box[table..]);
        if (offset > 1048576 || length is <= 0 or > 4194304) return null;
        long start = track.Index + size + (long)offset;
        return start >= header.Length ? (start, length) : null;
    }

    public async Task<byte[]> ReadAsync(bool picture, long from, long length, CancellationToken token)
    {
        ValidateRange(from, length, token);
        var bytes = GC.AllocateUninitializedArray<byte>((int)length);
        using var output = new MemoryStream(bytes, 0, bytes.Length, writable:true, publiclyVisible:true);
        await CopyRangeAsync(picture, from, length, output, token).ConfigureAwait(false);
        return bytes;
    }

    static void ValidateRange(long from, long length, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (from is < 0 or > 34359738368L || length is < 1 or > 16777216)
            throw new IOException("分轨范围无效。");
    }

    public async Task CopyRangeAsync(bool picture, long from, long length, Stream output, CancellationToken token)
    {
        ValidateRange(from, length, token);
        long start = output.CanSeek ? output.Position : -1;
        try { await TransferAsync(picture, from, length, output, token).ConfigureAwait(false); }
        catch (Exception ex) when (start >= 0 && !token.IsCancellationRequested &&
            ex is HttpRequestException { StatusCode: null or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout } or
                EndOfStreamException or HttpIOException or TaskCanceledException)
        {
            // Retry the same authorized range once. Overwrite any partial fragment.
            await Task.Delay(250, token).ConfigureAwait(false);
            output.Position = start;
            await TransferAsync(picture, from, length, output, token).ConfigureAwait(false);
        }
    }

    async Task TransferAsync(bool picture, long from, long length, Stream output, CancellationToken token)
    {
        long end = from + length - 1;
        using var request = Catalog.Request((picture ? video : audio).Location);
        request.Headers.Range = new RangeHeaderValue(from, end);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        var range = headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
            range.From != from || range.To != end || !(range.Length > end) ||
            headers.ContentLength is long size && size != length ||
            headers.ContentType?.MediaType is not ("video/mp4" or "audio/mp4" or "application/octet-stream"))
            throw new IOException("分轨数据不可用。");
        using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        // Never pin a full managed media fragment for the lifetime of the decoder.
        if (output is MemoryStream memory && memory.TryGetBuffer(out var target) &&
            memory.Position >= 0 && memory.Position + length <= target.Count)
        {
            await input.ReadExactlyAsync(target.AsMemory((int)memory.Position, (int)length), timeout.Token).ConfigureAwait(false);
            memory.Position += length;
            return;
        }
        var scratch = ArrayPool<byte>.Shared.Rent((int)Math.Min(length, 65536));
        try
        {
            while (length > 0)
            {
                int count = (int)Math.Min(scratch.Length, length);
                await input.ReadExactlyAsync(scratch.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                output.Write(scratch, 0, count);
                length -= count;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(scratch); }
    }
}
