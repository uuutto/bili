using System.Globalization;

namespace Bili.Core;

public enum RuleKind { Title, Description, Block, Trust }

public sealed record FilterEdit(Preferences Value, int Count, string? Error = null)
{
    public static FilterEdit Add(Preferences source, RuleKind kind, string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return new(source, 0, "请先输入规则");
        if (lines.Length > 100) return new(source, 0, "一次最多添加 100 条规则");
        if (kind is RuleKind.Title or RuleKind.Description)
        {
            var existing = kind == RuleKind.Title ? source.Words : source.DescriptionWords;
            var seen = existing.Select(RuleSet.Normalize).ToHashSet();
            var added = new List<string>();
            foreach (var line in lines)
            {
                var term = RuleSet.Normalize(line);
                if (term.Length == 0 || line.Length > 45) return new(source, 0, "每条关键词需要 1 至 45 个字符");
                if (seen.Add(term)) added.Add(line);
            }
            if (added.Count == 0) return new(source, 0, "这些关键词已存在");
            string[] merged = [.. existing, .. added];
            return new(kind == RuleKind.Title ? source with { Words = merged } :
                source with { DescriptionWords = merged }, added.Count);
        }

        bool trust = kind == RuleKind.Trust;
        var ids = trust ? source.TrustedAuthors : source.BlockedAuthors;
        var incoming = new HashSet<long>();
        foreach (var line in lines)
        {
            if (!long.TryParse(RuleSet.Normalize(line), NumberStyles.None, CultureInfo.InvariantCulture, out var uid) || uid <= 0)
                return new(source, 0, "UID 需要填写正整数，每行一个");
            incoming.Add(uid);
        }
        var mergedIds = ids.Union(incoming).ToArray();
        int count = mergedIds.Length - ids.Length;
        if (count == 0) return new(source, 0, "这些 UID 已存在");
        return new(trust ? source with { TrustedAuthors = mergedIds, BlockedAuthors = source.BlockedAuthors.Except(incoming).ToArray() }
            : source with { BlockedAuthors = mergedIds, TrustedAuthors = source.TrustedAuthors.Except(incoming).ToArray() }, count);
    }

    public static Preferences Hide(Preferences value, Item item) => value with
    {
        HiddenVideos = [.. value.HiddenVideos.Append(item.Key).Distinct()],
        Exceptions = [.. value.Exceptions.Where(k => k != item.Key)]
    };

    public static Preferences Restore(Preferences value, Item item)
    {
        var clean = value with { HiddenVideos = [.. value.HiddenVideos.Where(k => k != item.Key)] };
        return new RuleSet(clean).Evaluate(item).Hidden
            ? clean with { Exceptions = [.. clean.Exceptions.Append(item.Key).Distinct()] }
            : clean;
    }
}
