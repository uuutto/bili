using System.Text.Json;

namespace Bili.Core;

public sealed record VideoReply(long Id, string Name, string Message, long Created, int Likes, int Replies,
    int Level, bool Owner, bool Pinned, bool Liked);
public sealed record DiscussionPage(VideoReply[] Entries, int Total, bool More, bool Locked);

public sealed record DiscussionQuery(long Aid, bool Latest = false, int Page = 1, long Root = 0)
{
    public string Url
    {
        get
        {
            if (Aid <= 0 || Root < 0 || Page is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(Aid));
            const string endpoint = "https://api.bilibili.com/x/v2/reply";
            string path = Root > 0 ? $"/reply?type=1&oid={Aid}&root={Root}" : $"?type=1&oid={Aid}&sort={(Latest ? 0 : 2)}";
            return endpoint + path + $"&pn={Page}&ps=20";
        }
    }

    public DiscussionPage Parse(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var response = doc.RootElement;
            if (response.At("code").ValueKind != JsonValueKind.Number || !response.At("code").TryGetInt32(out int code))
                throw new CatalogError("评论数据暂不可用。");
            if (code is -352 or -403 or -412 or -509) throw new CatalogError("评论请求暂时受限，请稍后再试。", true);
            if (code == -101) throw new CatalogError("请登录后再查看评论。", sessionExpired:true);
            if (code == 12002) throw new CatalogError("该视频已关闭评论。");
            var data = response.At("data");
            var list = data.At("replies");
            if (code != 0 || list.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null))
                throw new CatalogError("暂时无法读取评论，请稍后重试。");
            var page = data.At("page");
            int count = page.Int("count");
            int size = page.Int("size");
            if (size <= 0) size = 20;
            var entries = new List<VideoReply>();
            var seen = new HashSet<long>();
            long owner = data.At("upper").Long("mid");
            void Add(JsonElement row, bool pinned)
            {
                long id = row.Long("rpid","rpid_str");
                var member = row.At("member");
                var message = row.At("content").Text("message").Trim();
                if (id <= 0 || message == "" || row.Long("oid") is > 0 and var oid && oid != Aid ||
                    Root != 0 && row.Long("root") is > 0 and var root && root != Root || !seen.Add(id)) return;
                string name = Catalog.Clean(member.Text("uname"), 48);
                entries.Add(new(id, name == "" ? "用户" : name,
                    message.Length > 2000 ? message[..1999] + "…" : message,
                    row.Long("ctime"), row.Int("like"), row.Int("rcount"),
                    Math.Clamp(member.At("level_info").Int("current_level"),0,6),
                    owner > 0 && owner == row.Long("mid"), pinned, row.Int("action") == 1));
            }
            if (Page == 1 && Root == 0)
            {
                Add(data.At("top").At("upper"), true);
                foreach (var row in data.At("top_replies").Rows().Take(3)) Add(row, true);
            }
            foreach (var row in list.Rows().Take(20)) Add(row, false);
            bool more = Page < 10000 && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() >= size &&
                (long)Page * size < count && entries.Count != 0;
            return new(entries.ToArray(), Math.Max(count, page.Int("acount")), more,
                data.At("control").At("input_disable").ValueKind == JsonValueKind.True);
        }
        catch (JsonException) { throw new CatalogError("评论数据暂不可用。"); }
    }
}

public sealed partial class Catalog
{
    public Task<DiscussionPage> DiscussionAsync(DiscussionQuery query, CancellationToken token) =>
        ReadAsync(query.Url, token, query.Parse);
}
