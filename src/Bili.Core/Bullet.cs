using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Bili.Core;

public sealed partial class Catalog
{
    public Task<Bullet[]> CommentsAsync(long cid, CancellationToken token) => cid > 0
        ? ReadAsync($"{VideoApi}/x/v1/dm/list.so?oid={cid}", token, Bullet.Read)
        : throw new ArgumentOutOfRangeException(nameof(cid));
}

public sealed record Bullet(double At, int Mode, int Color, string Text)
{
    public static Bullet[] Read(byte[] data)
    {
        try
        {
            using var input = new MemoryStream(data);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8388608
            });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "i")
                throw new CatalogError("暂时无法读取弹幕。");
            var items = new List<Bullet>();
            while (items.Count < 10000 && reader.ReadToFollowing("d"))
            {
                var p = reader.GetAttribute("p")?.Split(',', 5);
                if (p is not { Length: >= 4 } ||
                    !double.TryParse(p[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double at) ||
                    !(at is >= 0 and <= 604800) || !int.TryParse(p[1], out int mode) || mode is < 1 or > 6 ||
                    !int.TryParse(p[3], out int color) || color is < 0 or > 0xffffff) continue;
                using var subtree = reader.ReadSubtree();
                var content = XElement.Load(subtree).Value.Trim();
                if (content.Length is 0 or > 160 || content.Any(char.IsControl)) continue;
                items.Add(new Bullet(at, mode, color, content));
            }
            return items.OrderBy(b => b.At).ToArray();
        }
        catch (XmlException) { throw new CatalogError("弹幕数据暂不可用。"); }
    }

    public static int LowerBound(Bullet[] list, double time)
    {
        int lo = 0, hi = list.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (list[mid].At < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
