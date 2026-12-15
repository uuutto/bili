using Bili.Core;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

internal static partial class Test
{
    sealed class VideoStub : HttpMessageHandler
    {
        public string Response = """{"code":0,"data":{"quality":16,"format":"mp4","timelength":20000,"durl":[{"size":900000,"url":"https://cdn.bilivideo.com/movie.mp4?test=1"}]}}""";
        public int Blocks, Failures;
        public bool BadRange;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "api.bilibili.com")
            {
                if (!request.RequestUri.Query.Contains("cid=29&")) throw new Exception("wrong part");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(Response, Encoding.UTF8,"application/json") });
            }
            if (request.RequestUri.Host!="cdn.bilivideo.com" || request.Headers.Referrer == null) throw new Exception("bad request");
            var range=request.Headers.Range!.Ranges.Single();
            long a=range.From!.Value, b=range.To!.Value;
            Blocks++;
            if (Failures > 0)
            {
                Failures--;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            var data=new byte[b-a+1];
            for(int i=0;i<data.Length;i++) data[i]=(byte)(a+i);
            var body=new ByteArrayContent(data);
            body.Headers.ContentRange=new ContentRangeHeaderValue(BadRange?a+1:a,b,900000);
            body.Headers.ContentType=new MediaTypeHeaderValue("video/mp4");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content=body });
        }
    }
    static async Task NativeChecks()
    {
        var clip=video with { Page=2, Duration=20, Parts=[new(1,12,"A",20),new(2,29,"B",20)] };
        using var server=new VideoStub();
        using var http=new HttpClient(server);
        var api=new Catalog(http);
        await DashChecks(http, clip, server);
        await NativeSocialChecks();
        await DiscussionChecks();
        using var stream=await api.NativeAsync(clip,default) ?? throw new Exception("missing public stream");
        var bytes=new byte[32];
        server.Blocks=0;
        Check(stream.Length==900000 && await stream.ReadAsync(bytes)==32 && bytes[2]==2,"single MP4 starts from the selected part");
        stream.Seek(100,SeekOrigin.Begin);
        Check(await stream.ReadAsync(bytes)==32 && bytes[1]==101 && server.Blocks==1, "nearby read reuses bounded video buffer");
        stream.Seek(-3,SeekOrigin.End);
        Check(await stream.ReadAsync(bytes)==3 && bytes[0]==157 && await stream.ReadAsync(bytes)==0,"native seek and EOF");
        using var cancel=new CancellationTokenSource();
        cancel.Cancel();
        await Throws<OperationCanceledException>(async () => await stream.ReadExactlyAsync(bytes, cancel.Token),"cancel native read");
        server.BadRange=true;
        stream.Position=0;
        await Throws<IOException>(async () => await stream.ReadExactlyAsync(bytes),"reject a mismatched byte range");
        Check(await api.NativeAsync(clip with {EmbedAllowed=false},default)==null,"excluded videos never enter native playback");
        string good=server.Response;
        foreach(var response in new[]{good.Replace("cdn.bilivideo.com","cdn.bilivideo.com.invalid"),good.Replace("https:","http:"),
            good.Replace("\"quality\"","\"is_preview\":1,\"quality\""),good.Replace("20000","1000"),good.Replace("mp4","dash")})
        {
            server.Response=response;
            Check(await new Catalog(http).NativeAsync(clip,default)==null,"unsupported or untrusted stream is rejected before opening");
        }
    }
}
