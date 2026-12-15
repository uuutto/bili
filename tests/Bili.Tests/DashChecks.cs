using Bili.Core;
using System.Text;
using System.Xml.Linq;

internal static partial class Test
{
    static async Task DashChecks(HttpClient http, Item clip, VideoStub server)
    {
        const string reply = """
            {"code":0,"data":{"quality":80,"timelength":20000,"dash":{
             "video":[
              {"id":80,"codecs":"avc1.640033","bandwidth":2200000,"width":1920,"height":1080,
               "baseUrl":"https://other.invalid/a.m4s","backupUrl":["https://cdn.bilivideo.com/v.m4s?key=private"],
               "SegmentBase":{"Initialization":"0-899","indexRange":"900-1143"}},
              {"id":32,"codecs":"avc1.640032","bandwidth":500000,"width":854,"height":480,
               "base_url":"https://cdn.bilivideo.com/low.m4s","segment_base":{"initialization":"0-899","index_range":"900-1143"}}],
             "audio":[{"id":30280,"codecs":"mp4a.40.2","bandwidth":192000,
               "baseUrl":"https://cdn.bilivideo.com/a.m4s","SegmentBase":{"Initialization":"0-799","indexRange":"800-1043"}}]}}}
            """;
        var catalog = new Catalog(http);
        DashVideo? Parse(string json, int preferred = 0) => catalog.ParseDash(clip, Encoding.UTF8.GetBytes(json), preferred);
        Check(Catalog.DashRequest(clip) == "https://api.bilibili.com/x/player/playurl?bvid=" + clip.Id + "&cid=29&qn=80&fnval=16", "request the selected part with DASH");
        Check(Catalog.DashRequest(clip with { EmbedAllowed=false }) == null, "respect embedded playback rights");
        var source = Parse(reply) ?? throw new Exception("missing DASH pair");
        Check(source.Quality == 80 && source.Choices.SequenceEqual([80,32]), "auto selects highest offered compatible video");
        Check(Parse(reply,64)?.Quality == 32 && Parse(reply,32)?.Quality == 32, "respect lower resolution preference");
        Check(Parse(reply.Replace("avc1.640033","hvc1.1.6"))?.Quality == 32, "skip unsupported variant");
        Check(Parse(reply.Replace("cdn.bilivideo.com/v","cdn.bilivideo.com.invalid/v"))?.Quality == 32, "skip untrusted CDN");
        var xml = XDocument.Parse(source.Manifest);
        Check(xml.Descendants().Count(e => e.Name.LocalName == "SegmentBase") == 2 && !source.Manifest.Contains("private"), "two indexed tracks without signed URLs in manifest");
        foreach (var broken in new[]{reply.Replace("mp4a.40.2","unknown"), reply.Replace("800-1043","800-999999999"),
            reply.Replace("20000","5000"), reply.Replace("\"quality\"","\"is_preview\":1,\"quality\""),
            reply.Replace("\"quality\"","\"is_drm\":true,\"quality\""), reply.Replace("https:","http:")})
            Check(Parse(broken)==null,"exclude incomplete, restricted or untrusted DASH");
        var bytes = await source.ReadAsync(true, 1120, 32, default);
        Check(bytes.Length == 32 && bytes[0] == 96, "exact video fragment");
        await Throws<IOException>(async () => await source.ReadAsync(false, 0, 100000000, default), "cap DASH segment memory");
        using var buffer = new MemoryStream();
        await source.CopyRangeAsync(false, 1025, 135000, buffer, default);
        Check(buffer.Length == 135000 && buffer.GetBuffer()[0] == 1 && buffer.GetBuffer()[134999] == (135000 % 256),
            "bounded transfer into caller owned segment buffer");
        foreach (int version in new[] { 0, 1 })
        {
            var header = new byte[source.HeaderLength(true)];
            int boxSize = version == 0 ? 44 : 52;
            void Put(int offset, int value) => System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(900 + offset), value);
            Put(0, boxSize); Put(4, 0x73696478); Put(8, version << 24);
            Put(16, 1000); Put(boxSize - 20, 244 - boxSize); Put(boxSize - 16, 1); Put(boxSize - 12, 35000);
            Check(source.FirstRange(true, header) == (1144L, 35000), "first sidx range v" + version);
            Put(boxSize - 12, -1);
            Check(source.FirstRange(true, header) == null, "skip indirect sidx reference");
            Put(boxSize - 12, 5000000);
            Check(source.FirstRange(true, header) == null, "skip oversized startup segment");
            Put(boxSize - 12, 1); Put(boxSize - 16, 2);
            Check(source.FirstRange(true, header) == null, "truncated index is never speculated");
            Check(source.FirstRange(true, header[..912]) == null, "short header is ignored");
        }
        int prior = server.Blocks;
        server.Failures = 1;
        var recovered = await source.ReadAsync(true, 1120, 32, default);
        Check(recovered.SequenceEqual(bytes) && server.Blocks == prior + 2, "transient range failure retries once");
        server.Failures = 2;
        await Throws<HttpRequestException>(async () => await source.ReadAsync(true, 1120, 32, default), "persistent outage stops after second attempt");
        Check(server.Blocks == prior + 4, "bounded retry count");
        server.BadRange = true;
        await Throws<IOException>(async () => await source.ReadAsync(true, 1120, 32, default), "reject malformed range");
        Check(server.Blocks == prior + 5, "invalid content is never retried");
        server.BadRange = false;
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Throws<OperationCanceledException>(async () => await source.ReadAsync(false, 900, 100, stop.Token), "cancel DASH on switch");
    }
}
