using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Bili.Core;

public sealed partial class Catalog
{
    // Anonymous, single-file public VOD only. No profile data or persistence.
    public async Task<NativeVideo?> NativeAsync(Item video, CancellationToken token, CancellationToken? playback = null)
    {
        if (video.Kind != MediaKind.Video || !video.EmbedAllowed || !Address.Bv(video.Id) ||
            video.Parts.FirstOrDefault(p => p.Number == video.Page) is not { Cid: > 0, Duration: > 0 } part)
            return null;
        var data = await JsonAsync($"{VideoApi}/x/player/playurl?bvid={video.Id}&cid={part.Cid}&qn=32&fnval=1",
            token, playback: true).ConfigureAwait(false);
        var list = data.At("durl");
        if (data.Text("format") != "mp4" || data.Int("quality") is not (16 or 32) ||
            data.At("is_preview").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False) && data.Text("is_preview") != "0" ||
            data.At("is_drm").ValueKind == JsonValueKind.True || data.Int("is_drm") != 0 ||
            list.ValueKind != JsonValueKind.Array || list.GetArrayLength() != 1 ||
            Math.Abs(data.Long("timelength") / 1000d - part.Duration) > 2)
            return null;
        var file = list[0];
        long size = file.Long("size");
        if (size is < 1 or > 32L * 1024 * 1024 * 1024) return null;
        var url = file.Text("url");
        if (!AllowedMedia(url, ".mp4") && file.At("backup_url") is { ValueKind: JsonValueKind.Array } others)
            url = others.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!).FirstOrDefault(x => AllowedMedia(x, ".mp4")) ?? "";
        if (!AllowedMedia(url, ".mp4")) return null;
        return new NativeVideo(http, new Uri(url), size, playback ?? token);
    }

    static bool AllowedMedia(string raw, string extension) =>
            Uri.TryCreate(raw, UriKind.Absolute, out var u) && u.Scheme == "https" && u.IsDefaultPort &&
            u.UserInfo.Length == 0 && u.Fragment.Length == 0 && u.AbsolutePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            && (u.IdnHost.EndsWith(".bilivideo.com", StringComparison.OrdinalIgnoreCase) ||
                u.IdnHost.EndsWith(".bilivideo.cn", StringComparison.OrdinalIgnoreCase));
}

// A seekable, bounded window for Windows Media Foundation. Never save the
// temporary signed location, open a local listener or fetch the whole video.
public sealed class NativeVideo : Stream
{
    readonly HttpClient http;
    readonly Uri location;
    readonly CancellationToken lifetime;
    readonly byte[] block = new byte[256 * 1024];
    readonly SemaphoreSlim gate = new(1, 1);
    long start = -1, cursor;
    int buffered;
    volatile bool disposed;

    internal NativeVideo(HttpClient client, Uri uri, long length, CancellationToken token)
    {
        http = client;
        location = uri;
        Length = length;
        lifetime = token;
    }
    public override bool CanSeek => !disposed;
    public override bool CanRead => !disposed;
    public override bool CanWrite => false;
    public override long Length { get; }
    public override long Position { get => Interlocked.Read(ref cursor); set => Seek(value, SeekOrigin.Begin); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        long basis = origin switch
        {
            SeekOrigin.Current => Position, SeekOrigin.End => Length, SeekOrigin.Begin => 0,
            _ => throw new ArgumentException(nameof(origin))
        };
        var target = checked(basis + offset);
        if (target < 0) throw new IOException("无效的播放位置。");
        Interlocked.Exchange(ref cursor, target);
        return target;
    }
    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
    public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var token = linked.Token;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            long at = Position;
            if (at >= Length || destination.IsEmpty) return 0;
            if (at < start || at >= start + buffered)
                await FillAsync(at, token).ConfigureAwait(false);
            int index = (int)(at - start);
            int n = Math.Min(destination.Length, buffered - index);
            block.AsMemory(index, n).CopyTo(destination);
            if (Interlocked.CompareExchange(ref cursor, at + n, at) != at)
                throw new IOException("播放位置已改变。");
            return n;
        }
        finally { gate.Release(); }
    }
    async Task FillAsync(long at, CancellationToken token)
    {
        int count = (int)Math.Min(Length - at, block.Length);
        long end = at + count - 1;
        using var request = Catalog.Request(location);
        request.Headers.Range = new RangeHeaderValue(at, end);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        var headers = response.Content.Headers;
        var range = headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
            range.From != at || range.To != end || range.Length != Length ||
            headers.ContentLength is long size && size != count ||
            headers.ContentType?.MediaType is not ("video/mp4" or "application/octet-stream"))
            throw new IOException("视频分段不可用。");
        using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        buffered = 0;
        await input.ReadExactlyAsync(block.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
        start = at;
        buffered = count;
    }
    protected override void Dispose(bool disposing) { disposed = true; base.Dispose(disposing); }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
