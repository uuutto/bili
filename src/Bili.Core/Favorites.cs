using System.Text.Json;
namespace Bili.Core;

public sealed record FavoriteFolder(long Id, string Title)
{
    public override string ToString() => Title;
}
public sealed record FavoritePage(Item[] Videos, bool More);

public static partial class AccountLibrary
{
    public static string FolderUrl(long uid) => uid > 0
        ? $"https://api.bilibili.com/x/v3/fav/folder/created/list-all?up_mid={uid}"
        : throw new ArgumentOutOfRangeException(nameof(uid));
    public static string FavoriteUrl(long folder, int page) => folder > 0 && page is > 0 and <= 500
        ? $"https://api.bilibili.com/x/v3/fav/resource/list?media_id={folder}&pn={page}&ps=20&order=mtime&type=0&platform=web"
        : throw new ArgumentOutOfRangeException(nameof(folder));

    static JsonElement FavoriteData(JsonDocument doc)
    {
        var root = doc.RootElement;
        if (root.At("code").ValueKind != JsonValueKind.Number || !root.At("code").TryGetInt32(out int code)) throw Invalid();
        if (code == -101) throw new CatalogError("登录已失效，请重新登录。", sessionExpired: true);
        if (code is -352 or -403 or -412 or -509) throw new CatalogError("暂时无法读取收藏夹，请稍后再试。", true);
        if (code != 0) throw Invalid();
        return root.At("data");
    }
    public static FavoriteFolder[] Folders(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var data = FavoriteData(doc);
        var list = data.At("list");
        if (list.ValueKind != JsonValueKind.Array && data.Text("count") != "0") throw Invalid();
        return list.Rows().Select(row => new FavoriteFolder(row.Long("id"), Catalog.Clean(row.Text("title"), 80)))
            .Where(f => f.Id > 0 && f.Title != "").DistinctBy(f => f.Id).ToArray();
    }
    public static FavoritePage Favorites(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var data = FavoriteData(doc);
        var list = data.At("medias");
        if (list.ValueKind != JsonValueKind.Array && data.At("info").Text("media_count") != "0") throw Invalid();
        var items = new List<Item>();
        foreach (var row in list.Rows())
        {
            var id = row.Text("bvid", "bv_id");
            var title = Catalog.Clean(row.Text("title"));
            if (row.Int("type") != 2 || !Address.Bv(id) || title is "" or "已失效视频") continue;
            var author = row.At("upper");
            items.Add(new Item { Kind = MediaKind.Video, Id = id, Title = title,
                Author = Catalog.Clean(author.Text("name"), 70), AuthorId = author.Long("mid"),
                Duration = row.Int("duration"), Cover = Address.Image(row.Text("cover")) });
        }
        return new(items.DistinctBy(x => x.Key).ToArray(), data.At("has_more").ValueKind == JsonValueKind.True);
    }
}
