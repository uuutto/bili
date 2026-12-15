using System.Text.Json;

namespace Bili.Core;

public sealed record Series(string Title, Item[] Episodes)
{
    public static Series? Parse(JsonElement video, Item current)
    {
        var season = video.At("ugc_season");
        if (season.ValueKind != JsonValueKind.Object) return null;
        string title = Catalog.Clean(season.Text("title"), 80);
        var episodes = new List<Item>();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var section in season.At("sections").Rows())
        foreach (var row in section.At("episodes").Rows())
        {
            var arc = row.At("arc");
            string bv = row.Text("bvid");
            if (bv.Length == 0) bv = arc.Text("bvid");
            if (!Address.Bv(bv) || !seen.Add(bv)) continue;
            string name = Catalog.Clean(row.Text("title"), 150);
            if (name == "") name = Catalog.Clean(arc.Text("title"), 150);
            if (bv == current.Id)
                episodes.Add(current);
            else if (name != "")
                episodes.Add(new Item
                {
                    Kind = MediaKind.Video, Id = bv, Title = name,
                    Author = current.Author, AuthorId = current.AuthorId,
                    Cover = Address.Image(arc.Text("pic")), Duration = arc.Int("duration")
                });
            if (episodes.Count >= 500) break;
        }
        return episodes.Count >= 2 && episodes.Any(e => e.Id == current.Id)
            ? new(title == "" ? "视频合集" : title, episodes.ToArray()) : null;
    }
}
