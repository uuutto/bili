using System.Text.Json;

namespace Bili.Core;

// Time entries are not necessarily evenly spaced. Some sheets have a leading
// zero sentinel in addition to the time of the first frame.
public sealed class VideoShots
{
    readonly int[] seconds;
    readonly string[] sheets;
    readonly int columns, rows;
    VideoShots(int[] times, string[] urls, int width, int height)
        => (seconds, sheets, columns, rows) = (times, urls, width, height);

    public static VideoShots? Parse(JsonElement data)
    {
        int w = data.Int("img_x_len"), h = data.Int("img_y_len");
        if (w is < 1 or > 20 || h is < 1 or > 20) return null;
        var links = data.At("image").Rows().Take(257).Select(x => Address.Image(x.ToString())).ToArray();
        if (links.Length is 0 or > 256 || links.Contains("")) return null;
        var times = new List<int>();
        foreach (var stamp in data.At("index").Rows())
        {
            if (stamp.ValueKind != JsonValueKind.Number || !stamp.TryGetInt32(out int at) ||
                at is < 0 or > 604800 || times.Count > w * h * links.Length ||
                times.Count > 0 && times[^1] > at) return null;
            if (times.Count == 1 && times[0] == 0 && at == 0) continue;
            times.Add(at);
        }
        return times.Count == 0 ? null : new VideoShots(times.ToArray(), links, w, h);
    }
    public (string Url, int Column, int Row, int Columns) Frame(double at)
    {
        int found = Array.BinarySearch(seconds, (int)Math.Clamp(at, 0, 604800));
        int index = Math.Clamp(found < 0 ? ~found - 1 : found, 0, columns * rows * sheets.Length - 1);
        return (sheets[index / (columns * rows)], index % columns, index / columns % rows, columns);
    }
}

public sealed partial class Catalog
{
    public async Task<VideoShots?> ShotsAsync(Item video, CancellationToken ct)
    {
        if (video.Kind != MediaKind.Video || !Address.Bv(video.Id)) return null;
        long cid = video.Parts.FirstOrDefault(p => p.Number == video.Page)?.Cid ?? 0;
        if (cid <= 0 && video.Page != 1) return null;
        var url = $"{VideoApi}/x/player/videoshot?bvid={video.Id}&index=1";
        if (cid > 0) url += $"&cid={cid}";
        return VideoShots.Parse(await JsonAsync(url, ct).ConfigureAwait(false));
    }
}
