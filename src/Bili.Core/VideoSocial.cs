using System.Text.Json;

namespace Bili.Core;

public sealed record ReactionState(bool Liked, int Coins, bool Saved)
{
    public int Mask => (Liked ? 1 : 0) | (Coins > 0 ? 2 : 0) | (Saved ? 4 : 0);
}
public sealed record VideoFolder(long Id, string Title, bool Selected);

public static class VideoSocial
{
    static JsonElement Data(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.At("code").ValueKind != JsonValueKind.Number || !root.At("code").TryGetInt32(out int code))
                throw new CatalogError("无法确认操作结果。");
            if (code == 0) return root.At("data").ValueKind == JsonValueKind.Undefined ? default : root.At("data").Clone();
            if (code is -101 or -111) throw new CatalogError("账号验证已失效，请刷新登录状态。", sessionExpired:true);
            if (code is -352 or -403 or -412 or -509) throw new CatalogError("请求受限，请稍后再试。", true);
            throw new CatalogError($"B 站未接受此操作（{code}），请在官方页面确认。");
        }
        catch (JsonException) { throw new CatalogError("无法确认操作结果。"); }
    }
    public static bool Success(byte[] bytes) { Data(bytes); return true; }

    static bool Flag(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt32(out int i) && i is 0 or 1 => i == 1,
        _ => throw new CatalogError("账号状态暂不可用。")
    };
    public static ReactionState Relation(byte[] bytes)
    {
        var data = Data(bytes);
        if (!int.TryParse(data.Text("coin"), out int coins) || coins is < 0 or > 2)
            throw new CatalogError("无法读取投币状态。");
        return new(Flag(data.At("like")), coins, Flag(data.At("favorite")));
    }
    public static VideoFolder[] Folders(byte[] bytes)
    {
        var list = Data(bytes).At("list");
        if (list.ValueKind != JsonValueKind.Array) throw new CatalogError("未读取到收藏夹。");
        return list.Rows().Select(row => new VideoFolder(row.Long("id"), Catalog.Clean(row.Text("title"),80),
            Flag(row.At("fav_state")))).Where(f => f.Id > 0 && f.Title != "").DistinctBy(f => f.Id).ToArray();
    }
}

// Only these typed, relative endpoints are available to the account controller.
// The browser supplies its own session and CSRF field at submission time.
public sealed class VideoPost
{
    public string Path { get; }
    public string Form { get; }
    VideoPost(long aid, string path, string form)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        Path = "/x/" + path;
        Form = form;
    }
    public static VideoPost Like(long aid, bool on) =>
        new(aid,"web-interface/archive/like",$"aid={aid}&like={(on ? 1 : 2)}");
    public static VideoPost Coin(long aid, int amount) => amount is 1 or 2
        ? new(aid,"web-interface/coin/add",$"aid={aid}&multiply={amount}&select_like=0")
        : throw new ArgumentOutOfRangeException(nameof(amount));
    public static VideoPost Favorite(long aid, VideoFolder[] folders, long[] selected)
    {
        var add = folders.Where(f => !f.Selected && selected.Contains(f.Id)).Select(f => f.Id);
        var remove = folders.Where(f => f.Selected && !selected.Contains(f.Id)).Select(f => f.Id);
        return new(aid, "v3/fav/resource/deal", $"rid={aid}&type=2&add_media_ids={string.Join(',',add)}&del_media_ids={string.Join(',',remove)}");
    }
    public static VideoPost History(long aid, long cid, int seconds, long started) =>
        cid > 0 && seconds is >= -1 and <= 604800
            ? new(aid,"click-interface/web/heartbeat",$"aid={aid}&cid={cid}&played_time={seconds}&start_ts={started}&type=3&dt=2&play_type=0")
            : throw new ArgumentOutOfRangeException(nameof(seconds));
    public static VideoPost LikeReply(long aid, long id, bool on) => id > 0
        ? new(aid,"v2/reply/action",$"type=1&oid={aid}&rpid={id}&action={(on ? 1 : 0)}")
        : throw new ArgumentOutOfRangeException(nameof(id));

    public static VideoPost Reply(long aid, long root, long parent, string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > 1000 || root < 0 || parent < 0 ||
            (root == 0) != (parent == 0)) throw new ArgumentException("评论内容或目标无效。");
        return new(aid, "v2/reply/add", $"type=1&oid={aid}&plat=1&root={root}&parent={parent}&message={Uri.EscapeDataString(message)}");
    }

    public static VideoPost Comment(long aid, long cid, int milliseconds, string message)
    {
        if (message.Length is 0 or > 100 || message.Any(char.IsControl) || cid <= 0 || milliseconds < 0)
            throw new ArgumentException("弹幕内容或位置无效。");
        long rnd = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        return new(aid,"v2/dm/post",$"type=1&oid={cid}&aid={aid}&progress={milliseconds}&color=16777215&fontsize=25&pool=0&mode=1&rnd={rnd}&msg={Uri.EscapeDataString(message)}");
    }
}
