using System.Text;
using System.Text.RegularExpressions;

namespace Bili.Core;

public readonly record struct Verdict(bool Hidden, string Explanation, bool Suspect = false)
{
    public static readonly Verdict Show = new(false, "");
}
public sealed record Review(Item Video, Verdict Verdict);

public sealed partial class RuleSet
{
    readonly FilterLevel level;
    readonly string[] terms, descriptionTerms;
    readonly HashSet<long> trusted;
    readonly HashSet<string> hidden;
    readonly HashSet<long> authors;
    readonly HashSet<string> exceptions;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespaces();
    [GeneratedRegex(@"(?:^[【\[\(「『\s]*(?:本期)?(?:商业推广|广告推广|付费推广|推广视频|商业广告|贊助廣告)(?:[】\]\)」』\s:：·]|$)|^[【\[「『(]\s*(?:[广廣]\s*告|推\s*[广廣])\s*[】\]」』)]|(?:本视频|本期视频)(?:是|为|為)(?:一条|一支)?(?:商业)?广告(?:[，。！!]|$))", RegexOptions.CultureInvariant)]
    private static partial Regex ClearAdvertising();
    [GeneratedRegex(@"[\u200B\u2060\uFEFF\u00AD]", RegexOptions.CultureInvariant)]
    private static partial Regex Invisible();
    [GeneratedRegex(@"(?:没有|不含|并非|无|無|非)(?:任何)?(?:商业合作|商業合作|品牌合作|合作推广|恰饭推广|恰饭视频)", RegexOptions.CultureInvariant)]
    private static partial Regex NegativeDisclosure();
    [GeneratedRegex(@"(?:本期|本视频)由[^，。！？\n]{1,48}(?:赞助|贊助|冠名|独家支持)", RegexOptions.CultureInvariant)]
    private static partial Regex SponsorCredit();
    static readonly string[] Cooperation = ["商业合作", "本期赞助", "品牌合作", "恰饭推广", "合作推广", "品牌贊助", "商業合作", "恰饭视频"];
    static readonly string[] Purchase = ["点击购买", "点击下方购买", "下单立减", "领券", "专属优惠", "购买链接", "限时下单", "下单链接", "橱窗下单", "优惠码", "購買連結", "下單立減", "領券"];
    public static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return "";
        try
        {
            return Whitespaces().Replace(Invisible().Replace(s.Normalize(NormalizationForm.FormKC), "").ToUpperInvariant(), " ").Trim();
        }
        catch (ArgumentException) { return s.Trim().ToUpperInvariant(); }
    }
    public RuleSet(Preferences prefs)
    {
        level = prefs.Filtering;
        terms = prefs.Words.Select(Normalize).Where(s => s.Length > 0).Distinct().ToArray();
        descriptionTerms = prefs.DescriptionWords.Select(Normalize).Where(s => s.Length > 0).Distinct().ToArray();
        hidden = [.. prefs.HiddenVideos];
        trusted = [.. prefs.TrustedAuthors.Where(x => x > 0)];
        authors = [.. prefs.BlockedAuthors.Where(x => x > 0)];
        exceptions = [.. prefs.Exceptions];
    }
    public Verdict Evaluate(Item item, bool personal = false)
    {
        if (level == FilterLevel.Off || item.Kind != MediaKind.Video || !item.AllowFilter || personal || exceptions.Count != 0 && exceptions.Contains(item.Key))
            return Verdict.Show;
        if (hidden.Count != 0 && hidden.Contains(item.Key))
            return new(true, "已手动隐藏这条视频");
        if (item.Promotion)
            return new(true, "来源标明推广");
        if (authors.Contains(item.AuthorId))
            return new(true, $"已屏蔽 UP 主 · UID {item.AuthorId}");
        string title = Normalize(item.Title);
        foreach (var term in terms)
            if (title.Contains(term, StringComparison.Ordinal))
                return new(true, $"命中标题词「{term}」");
        string description = Normalize(item.Description);
        foreach (var term in descriptionTerms)
            if (description.Contains(term, StringComparison.Ordinal))
                return new(true, $"命中简介词「{term}」");
        if (trusted.Contains(item.AuthorId)) return Verdict.Show;
        if (ClearAdvertising().IsMatch(title))
            return new(true, "标题明确标注广告或推广");
        string content = NegativeDisclosure().Replace(title + "\n" + description, "");
        bool cooperation = item.Partnership || Cooperation.Any(word => content.Contains(word, StringComparison.Ordinal)) ||
            SponsorCredit().IsMatch(content);
        if (!cooperation)
            return Verdict.Show;
        bool purchase = Purchase.Any(word => content.Contains(word, StringComparison.Ordinal));
        if (purchase && level == FilterLevel.Strict)
            return new(true, "合作说明与购买引导同时出现");
        return new(false, purchase ? "合作说明与购买引导" : "包含合作说明", true);
    }
    public List<Review> Inspect(IEnumerable<Item> items, bool personal = false) =>
        items.DistinctBy(x => x.Key).Select(x => new Review(x, Evaluate(x, personal))).ToList();
}
