using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Runtime.InteropServices;
using Windows.Media.Core;
using Windows.Media.Streaming.Adaptive;
using Windows.Storage.Streams;

namespace Bili.Desktop;

// Both tracks use the same Windows playback clock. No second player or disk remux.
internal sealed class NativePlayback : IDisposable
{
    readonly IRandomAccessStream? file;
    readonly AdaptiveMediaSource? adaptive;
    readonly byte[]? videoHeader, audioHeader;
    readonly CancellationToken lifetime;
    sealed record Pending(long From, int Length, Task<IBuffer?> Data);
    Pending? firstVideo, firstAudio;
    public DashVideo? Dash { get; }
    public string? Profile { get; }
#if BILI_QA
    public int VideoSegments, AudioSegments, PrimedSegments;
#endif

    public NativePlayback(NativeVideo stream) => file = stream.AsRandomAccessStream();

    NativePlayback(DashVideo dash, string? profile, AdaptiveMediaSource source, byte[] picture, byte[] audio, CancellationToken token)
    {
        Dash = dash;
        Profile = profile;
        videoHeader = picture;
        audioHeader = audio;
        lifetime = token;
        adaptive = source;
        adaptive.DownloadRequested += Download;
    }

    public static async Task<NativePlayback> OpenAsync(DashVideo dash, string? profile, CancellationToken setup, CancellationToken playback)
    {
        using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(dash.Manifest));
        using var input = buffer.AsInputStream();
        var manifest = AdaptiveMediaSource.CreateFromStreamAsync(input, new Uri("https://media.invalid/stream.mpd"),
            "application/dash+xml").AsTask(setup);
        // Each track's init and sidx are adjacent. Fetch the two small headers
        // concurrently with manifest parsing instead of four serial requests.
        var picture = dash.ReadAsync(true, 0, dash.HeaderLength(true), setup);
        var audio = dash.ReadAsync(false, 0, dash.HeaderLength(false), setup);
        try
        {
            await Task.WhenAll(manifest, picture, audio);
            setup.ThrowIfCancellationRequested();
            var source = (await manifest).MediaSource ?? throw new IOException("不支持此分轨格式。");
            return new NativePlayback(dash, profile, source, await picture, await audio, playback);
        }
        catch
        {
            if (manifest.IsCompletedSuccessfully) manifest.Result.MediaSource?.Dispose();
            throw;
        }
    }

    public void Prime()
    {
        if (Dash == null) return;
        firstVideo = First(true, videoHeader!);
        firstAudio = First(false, audioHeader!);
        Pending? First(bool picture, byte[] header) =>
            Dash.FirstRange(picture, header) is { } range
                ? new Pending(range.From, range.Length, TryRead(picture, range.From, range.Length)) : null;
    }

    async Task<IBuffer?> TryRead(bool picture, long from, int length)
    {
        try { return await ReadBuffer(picture, from, length).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or
            COMException or ObjectDisposedException or ArgumentException or NotSupportedException) { return null; }
    }

    async Task<IBuffer> ReadBuffer(bool picture, long from, long length)
    {
        lifetime.ThrowIfCancellationRequested();
        if (length is < 1 or > 16777216) throw new IOException();
        var buffer = new Windows.Storage.Streams.Buffer((uint)length);
        using var stream = buffer.AsStream();
        await Dash!.CopyRangeAsync(picture, from, length, stream, lifetime).ConfigureAwait(false);
        buffer.Length = (uint)length;
        return buffer;
    }

    async void Download(AdaptiveMediaSource sender, AdaptiveMediaSourceDownloadRequestedEventArgs args)
    {
        var defer = args.GetDeferral();
        try
        {
            lifetime.ThrowIfCancellationRequested();
            bool picture = args.ResourceUri.AbsoluteUri switch
            {
                "https://media.invalid/video.m4s" => true,
                "https://media.invalid/audio.m4s" => false,
                _ => throw new IOException()
            };
            long from = checked((long)(args.ResourceByteRangeOffset ?? throw new IOException()));
            long length = checked((long)(args.ResourceByteRangeLength ?? throw new IOException()));
            var header = (picture ? videoHeader : audioHeader)!;
            if (length > 0 && from <= header.Length - length)
                args.Result.Buffer = header.AsBuffer((int)from, (int)length);
            else
            {
                var pending = Interlocked.Exchange(ref (picture ? ref firstVideo : ref firstAudio), null);
                IBuffer? data = pending != null && pending.From == from && pending.Length == length
                    ? await pending.Data.ConfigureAwait(false) ?? throw new IOException("首段读取失败。") : null;
#if BILI_QA
                if (data != null) Interlocked.Increment(ref PrimedSegments);
#endif
                data ??= await ReadBuffer(picture, from, length).ConfigureAwait(false);
                lifetime.ThrowIfCancellationRequested();
                args.Result.Buffer = data;
#if BILI_QA
                Interlocked.Increment(ref (picture ? ref VideoSegments : ref AudioSegments));
#endif
            }
        }
        catch (Exception)
        {
            // Fail this request locally. Never retry through the system HTTP stack.
            try { args.Result.ExtendedStatus = 0x80004005; }
            catch (Exception ex) when (lifetime.IsCancellationRequested || ex is COMException or ObjectDisposedException) { }
        }
        finally
        {
            try { defer.Complete(); }
            catch (Exception ex) when (lifetime.IsCancellationRequested || ex is COMException or ObjectDisposedException) { }
        }
    }

    public MediaSource CreateSource() => adaptive != null ? MediaSource.CreateFromAdaptiveMediaSource(adaptive)
        : MediaSource.CreateFromStream(file!, "video/mp4");

    public void Dispose()
    {
        if (adaptive != null)
        {
            adaptive.DownloadRequested -= Download;
            adaptive.Dispose();
        }
        file?.Dispose();
    }
}
