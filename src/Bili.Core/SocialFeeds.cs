using System.Text.Json;

namespace Bili.Core;

public static partial class AccountLibrary
{
    // These modes share a page but have different server-side pagination.
    public static LibraryCursor? Start(PageId page, bool filtered) => (page, filtered) switch
    {
        (PageId.Dynamics, true) => new(1, 0, "video"),
        (PageId.Live, true) => new(1, 0, "onair"),
        _ => null
    };

    static long PageNumber(LibraryCursor? cursor) => Math.Clamp(cursor?.Max ?? 1, 1, 10000);
    static string DynamicUrl(LibraryCursor? cursor)
    {
        string mode = cursor?.Business == "video" ? "video" : "all";
        int zone = -(int)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.Now).TotalMinutes;
        string offset = Uri.EscapeDataString(cursor?.Offset ?? "");
        return $"https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/all?timezone_offset={zone}&type={mode}&offset={offset}&page={PageNumber(cursor)}";
    }

    static LibraryPage ReadFollows(JsonElement data, LibraryCursor? cursor)
    {
        bool onAir = cursor?.Business == "onair";
        var list = onAir && data.At("rooms").ValueKind == JsonValueKind.Array ? data.At("rooms") : data.At("list");
        if (list.ValueKind != JsonValueKind.Array)
        {
            if (onAir && (data.Text("live_count", "live_num", "count") == "0" || data.At("rooms").ValueKind == JsonValueKind.Null) ||
                !onAir && data.Text("totalPage", "total_page", "total") == "0")
                return new([], null, 0);
            throw Invalid();
        }

        int skipped = 0;
        var entries = new List<LibraryEntry>();
        var seen = new HashSet<string>();
        foreach (var room in list.EnumerateArray())
        {
            var item = Catalog.ParseRoom(room);
            if (item == null)
            {
                skipped++;
                continue;
            }
            if (!seen.Add(item.Id))
                continue;
            bool? live = room.At("live_status").ValueKind is JsonValueKind.Number or JsonValueKind.String ?
                room.Int("live_status") == 1 : onAir ? true : null;
            if (onAir && live != true)
                continue;
            var title = room.Text("title") == "" ? item.Author + "的直播间" : item.Title;
            entries.Add(new(item with
            {
                Title = title,
                OnAir = live
            }, 0, 0));
        }
        long current = PageNumber(cursor);
        var total = Math.Min(10000, data.Long("totalPage", "total_page"));
        LibraryCursor? next = !onAir && current < total && list.GetArrayLength() > 0 ? new(current + 1, 0, "following") : null;
        return new(entries, next, skipped);
    }

    static LibraryPage ReadDynamics(JsonElement data, LibraryCursor? cursor)
    {
        var rows = data.At("items");
        bool more = data.At("has_more").ValueKind == JsonValueKind.True || data.Int("has_more") == 1;
        if (rows.ValueKind != JsonValueKind.Array)
        {
            if (rows.ValueKind == JsonValueKind.Null && !more && data.At("has_more").ValueKind == JsonValueKind.False)
                return new([], null, 0);
            throw Invalid();
        }
        var seen = new HashSet<string>();
        var list = new List<LibraryEntry>();
        int skipped = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var id = row.Text("id_str", "id");
            if (!Address.PostId(id))
            {
                skipped++;
                continue;
            }
            if (!seen.Add(id) || row.Text("type") is "DYNAMIC_TYPE_AD" or "DYNAMIC_TYPE_NONE")
                continue;
            var post = ReadPost(row, id);
            if (cursor?.Business == "video" && post.Kind != MediaKind.Video)
                continue;
            list.Add(new(post, 0, 0, id));
        }
        string token = data.Text("offset");
        long page = PageNumber(cursor);
        LibraryCursor? next = more && page < 10000 && token.Length is > 0 and <= 256 && token != cursor?.Offset
            ? new(page + 1, 0, cursor?.Business == "video" ? "video" : "all", token) : null;
        return new(list, next, skipped);
    }

    static Item ReadPost(JsonElement row, string id)
    {
        var modules = row.At("modules");
        var owner = modules.At("module_author");
        var content = modules.At("module_dynamic");
        var original = row.At("orig").At("modules").At("module_dynamic");
        bool forwarded = original.ValueKind == JsonValueKind.Object;
        var major = forwarded ? original.At("major") : content.At("major");
        var archive = major.At("archive");
        string text = Catalog.Clean(content.At("desc").Text("text"), 1500);
        var note = Catalog.Clean(original.At("desc").Text("text"), 900);
        if (note != "")
            text = text == "" ? note : text + " · " + note;
        string bvid = archive.Text("bvid");
        bool video = Address.Bv(bvid);
        var article = major.At("article");
        var draw = major.At("draw").At("items").Rows().FirstOrDefault();
        string photo = article.At("covers").Rows().FirstOrDefault().ToString();
        var detail = video ? archive : article.ValueKind == JsonValueKind.Object ? article :
            major.At("opus").ValueKind == JsonValueKind.Object ? major.At("opus") : major.At("common");
        if (text == "")
            text = Catalog.Clean(detail.At("summary").Text("text"), 1500);
        if (text == "")
            text = Catalog.Clean(detail.Text("desc", "summary"), 1500);
        string title = Catalog.Clean(detail.Text("title"));
        if (title == "")
            title = text == "" ? "查看原动态" : Catalog.Clean(text);
        string cover = new[] { detail.Text("cover"), draw.Text("src"), photo,
            detail.At("pics").Rows().FirstOrDefault().Text("url", "src"), major.At("pgc").Text("cover") }
            .Select(Address.Image).FirstOrDefault(u => u.Length > 0) ?? "";
        return new Item
        {
            Kind = video ? MediaKind.Video : MediaKind.Post,
            Id = video ? bvid : id,
            Title = title,
            Author = Catalog.Clean(owner.Text("name"), 70),
            AuthorId = owner.Long("mid"),
            Created = owner.Long("pub_ts"),
            Section = forwarded ? "转发" : video ? "投稿视频" : article.ValueKind == JsonValueKind.Object ? "专栏" : cover != "" ? "图文" : "文字",
            Description = text,
            Cover = cover,
            Duration = Catalog.Duration(archive.Text("duration_text", "duration"))
        };
    }
}
