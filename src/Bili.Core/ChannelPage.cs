using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bili.Core;

// The public channel and photography pages server-render a dictionary of
// strings and numbers followed by the cards. Decode data only, never execute JS.
internal static partial class ChannelPage
{
    const int Limit = 2 * 1024 * 1024;
    [GeneratedRegex(""" "(?:\\.|[^"\\])*" | void[ ]0 | [a-zA-Z_$][a-zA-Z0-9_$]* | -?[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)? """,
        RegexOptions.NonBacktracking | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Tokens();

    static JsonDocument ReadState(string html, string variable)
    {
        string start = "window." + variable + "=(function(";
        int a = html.IndexOf(start, StringComparison.Ordinal);
        if (a < 0)
            throw new JsonException();
        a += start.Length;
        int end = html.IndexOf("</script>", a, StringComparison.OrdinalIgnoreCase);
        if (end < a || end - a > Limit)
            throw new JsonException();
        string data = html[a..end].TrimEnd(' ', '\t', '\r', '\n', ';');
        const string separator = "){return ";
        int b = data.IndexOf(separator, StringComparison.Ordinal);
        int c = data.LastIndexOf("}(", StringComparison.Ordinal);
        if (b < 0 || c < b + separator.Length || !data.EndsWith("))", StringComparison.Ordinal))
            throw new JsonException();
        var keys = data[..b].Split(',');
        if (keys.Length > 16000)
            throw new JsonException();
        string values = Tokens().Replace(data[(c + 2)..^2], match => match.Value == "void 0" ? "null" : match.Value);
        using var dict = JsonDocument.Parse("[" + values + "]");
        if (dict.RootElement.GetArrayLength() != keys.Length)
            throw new JsonException();
        var lookup = new Dictionary<string, string>(keys.Length, StringComparer.Ordinal);
        int i = 0;
        foreach (var value in dict.RootElement.EnumerateArray())
        {
            if (value.ValueKind is JsonValueKind.Array or JsonValueKind.Object || !lookup.TryAdd(keys[i++], value.GetRawText()))
                throw new JsonException();
        }
        string body = data[(b + separator.Length)..c];
        var json = new StringBuilder(body.Length);
        int offset = 0;
        foreach (var token in Tokens().EnumerateMatches(body))
        {
            json.Append(body, offset, token.Index - offset);
            offset = token.Index + token.Length;
            string name = body[token.Index..offset];
            if (name[0] == '"' || char.IsAsciiDigit(name[0]) || name[0] == '-')
                json.Append(name);
            else if (offset < body.Length && body[offset] == ':')
                json.Append('"').Append(name).Append('"');
            else
                json.Append(lookup.GetValueOrDefault(name, name == "void 0" ? "null" : name));
            if (json.Length > Limit * 2)
                throw new JsonException();
        }
        json.Append(body, offset, body.Length - offset);
        return JsonDocument.Parse(json.ToString());
    }

    public static BrowseResult Read(byte[] bytes, Topic topic, int page, bool live = false)
    {
        bool search = topic.Query != null;
        using var doc = ReadState(Encoding.UTF8.GetString(bytes), search ? "__pinia" : "__initialState");
        var root = doc.RootElement;
        var data = root.At("searchTypeResponse").At("searchTypeResponse");
        var rows = live ? data.At("result").At("live_room") : data.At("result");
        if (search && data.Int("page") != page)
            throw new CatalogError("未取得当前页搜索结果，请稍后再试。");
        if (search && rows.ValueKind is JsonValueKind.Array && rows.GetArrayLength() == 0)
            return new([], false);
        var results = live ? rows.Rows().Select(j => Catalog.ParseRoom(j)) :
            search ? rows.Rows().Select(Catalog.ParseVideo) :
            root.At("global").At("headCardList").Rows().Select(j => Card(j, topic.Label));
        var items = results.OfType<Item>().DistinctBy(i => i.Key).Take(100).ToList();
        if (items.Count == 0)
            throw new CatalogError("分区暂时没有可用内容，请稍后刷新。");
        var info = live ? data.At("pageinfo").At("live_room") : data;
        return new(items, search && page < info.Int("numPages", "pages"));
    }

    static Item? Card(JsonElement entry, string label)
    {
        string id = entry.Text("bvid");
        var title = Catalog.Clean(entry.At("title").Text("text", "title"));
        if (!Address.Bv(id) || title.Length == 0)
            return null;
        var up = entry.At("author");
        string name = up.Text("name");
        int split = name.LastIndexOf(" · ", StringComparison.Ordinal);
        var stats = entry.At("stats").Rows().ToArray();
        string views = stats.FirstOrDefault().Text("text");
        long factor = views.EndsWith('万') ? 10000 : views.EndsWith('亿') ? 100000000 : 1;
        decimal.TryParse(views.TrimEnd('万', '亿'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal count);
        return new Item
        {
            Kind = MediaKind.Video,
            Id = id,
            Title = title,
            Section = label,
            Cover = Address.Image(entry.Text("cover")),
            Author = Catalog.Clean(split > 0 ? name[..split] : name, 70),
            AuthorId = up.Long("mid"),
            Duration = Catalog.Duration(stats.LastOrDefault().Text("text")),
            Views = count >= 0 && count < 100_000_000_000 ? (long)(count * factor) : 0,
            Promotion = entry.Int("is_ad") == 1 || entry.At("is_ad").ValueKind == JsonValueKind.True || entry.Text("badge") is "广告" or "推广",
            Partnership = entry.Text("badge") is "商业合作" or "品牌合作"
        };
    }
}
