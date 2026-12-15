using System.Text.Json;

namespace Bili.Core;

public sealed record LibraryCursor(long Max, long ViewAt, string Business, string Offset = "");
public sealed record LibraryEntry(Item Media, int Seconds, long Viewed, string DynamicId = "");
public sealed record LibraryPage(List<LibraryEntry> Entries, LibraryCursor? Next, int Unavailable);

// Decode account collections in memory. No raw response, cursor or watch
// progress from another device is passed to the local SQLite library.
public static partial class AccountLibrary
{
    public const int MaxBytes = 16 * 1024 * 1024;
    public static string PageUrl(PageId page) => page switch
    {
        PageId.Dynamics => "https://t.bilibili.com/",
        PageId.Live => "https://live.bilibili.com/",
        PageId.Popular => "https://www.bilibili.com/v/popular/weekly/",
        PageId.Ranking => "https://www.bilibili.com/v/popular/rank/all/",
        PageId.Later => "https://www.bilibili.com/watchlater/",
        PageId.History => "https://www.bilibili.com/account/history",
        _ => throw new ArgumentOutOfRangeException(nameof(page))
    };
    public static string Url(PageId page, LibraryCursor? cursor = null) => page switch
    {
        PageId.Dynamics => DynamicUrl(cursor),
        PageId.Live when cursor?.Business == "onair" => "https://api.live.bilibili.com/xlive/web-ucenter/v1/xfetter/GetWebList?hit_ab=true",
        PageId.Live => $"https://api.live.bilibili.com/xlive/web-ucenter/user/following?page={PageNumber(cursor)}&page_size=10&ignoreRecord=1&hit_ab=true",
        PageId.Later => "https://api.bilibili.com/x/v2/history/toview/web?jsonp=jsonp",
        PageId.History => "https://api.bilibili.com/x/web-interface/history/cursor?" +
            $"max={cursor?.Max ?? 0}&view_at={cursor?.ViewAt ?? 0}&business={Uri.EscapeDataString(cursor?.Business ?? "")}&ps=30&type=all",
        _ => throw new ArgumentOutOfRangeException(nameof(page))
    };
    static CatalogError Invalid() => new("未能读取账号列表，请刷新或打开站内列表。");
    public static LibraryPage Parse(PageId page, ReadOnlyMemory<byte> bytes, LibraryCursor? previous = null)
    {
        if (page is not (PageId.Later or PageId.History or PageId.Live or PageId.Dynamics))
            throw new ArgumentOutOfRangeException(nameof(page));
        if (bytes.Length is < 2 or > MaxBytes)
            throw Invalid();
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 48 });
            var root = doc.RootElement;
            if (root.At("code").ValueKind != JsonValueKind.Number || !root.At("code").TryGetInt32(out int code))
                throw Invalid();
            if (code == -101)
                throw new CatalogError("登录状态已失效，请在账号菜单刷新账号状态。", sessionExpired: true);
            if (code is -352 or -403 or -412 or -509)
                throw new CatalogError("B 站暂时限制读取账号列表，请稍后刷新。", true);
            if (code != 0)
                throw Invalid();
            var data = root.At("data");
            if (page == PageId.Live)
                return ReadFollows(data, previous);
            if (page == PageId.Dynamics)
                return ReadDynamics(data, previous);
            var list = data.At("list");
            if (list.ValueKind == JsonValueKind.Null && data.Text("count") == "0")
                return new([], null, 0);
            if (list.ValueKind != JsonValueKind.Array)
                throw Invalid();

            var entries = new List<LibraryEntry>();
            var seen = new HashSet<string>();
            int skipped = 0;
            foreach (var row in list.EnumerateArray())
            {
                var media = page == PageId.Later ? Later(row) : History(row);
                if (media == null)
                {
                    skipped++;
                    continue;
                }
                if (!seen.Add(page == PageId.Later ? media.Key : media.PartKey))
                    continue;
                int pos = row.Int("progress");
                if (media.IsLive || pos < 0 || pos > 604800 || media.Duration > 0 && pos >= media.Duration - 2)
                    pos = 0;
                entries.Add(new(media, pos, row.Long("view_at", "add_at")));
            }
            LibraryCursor? next = null;
            if (page == PageId.History && list.GetArrayLength() > 0 && data.At("has_more").ValueKind != JsonValueKind.False)
            {
                var cursor = data.At("cursor");
                var hint = new LibraryCursor(cursor.Long("max"), cursor.Long("view_at"), cursor.Text("business"));
                if (hint.Max > 0 && hint.ViewAt > 0 && hint.Business.Length <= 32 && previous != hint)
                    next = hint;
            }
            return new(entries, next, skipped);
        }
        catch (JsonException) { throw Invalid(); }
    }
    static Item? Later(JsonElement row)
    {
        var media = Catalog.ParseVideo(row);
        if (media == null)
            return null;
        var cid = row.Long("cid");
        int page = (cid > 0 ? media.Parts.FirstOrDefault(p => p.Cid == cid)?.Number : null) ?? row.Int("page");
        return media.AtPage(page is > 0 and <= 10000 ? page : 1);
    }

    static Item? History(JsonElement row)
    {
        var history = row.At("history");
        string type = history.Text("business");
        bool live = type == "live";
        if (!live && type is not ("archive" or "pgc" or ""))
            return null;
        var id = live ? history.Text("oid") : history.Text("bvid");
        var title = Catalog.Clean(row.Text("title"));
        if (title == "" || (live ? !Address.Room(id) : !Address.Bv(id)))
            return null;
        int page = history.Int("page");
        return new Item
        {
            Id = id,
            Kind = live ? MediaKind.Live : MediaKind.Video,
            Title = title,
            Author = Catalog.Clean(row.Text("author_name", "show_title"), 70),
            AuthorId = row.Long("author_mid"),
            Cover = Address.Image(row.Text("cover")),
            Duration = Math.Clamp(row.Int("duration"), 0, 604800),
            Page = !live && page is > 0 and <= 10000 ? page : 1,
            Section = Catalog.Clean(row.Text("tag_name", "badge"), 36),
            OnAir = null
        };
    }
}
