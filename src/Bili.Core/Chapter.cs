using System.Text.RegularExpressions;

namespace Bili.Core;

public sealed partial record Chapter(int Seconds, string Title)
{
    [GeneratedRegex(@"^\s*[\[【(（]?(?:([0-9]{1,2}):)?([0-9]{1,3}):([0-5][0-9])(?:[\]】)）\s：:·—-]+)(.{1,120})$")]
    private static partial Regex Stamp();

    public static Chapter[] Parse(string description, int duration)
    {
        if (string.IsNullOrWhiteSpace(description) || !description.Contains(':')) return [];
        var times = new SortedDictionary<int, Chapter>();
        foreach (var line in description.Split('\n', StringSplitOptions.TrimEntries))
        {
            var m = Stamp().Match(line);
            if (!m.Success) continue;
            int minutes = int.Parse(m.Groups[2].Value);
            if (m.Groups[1].Success && minutes >= 60) continue;
            int start = (m.Groups[1].Success ? int.Parse(m.Groups[1].Value) * 3600 : 0) +
                minutes * 60 + int.Parse(m.Groups[3].Value);
            string title = m.Groups[4].Value.Trim();
            if (title.Length > 0 && (duration <= 0 || start < duration))
                times.TryAdd(start, new(start, title));
            if (times.Count >= 60) break;
        }
        return times.Count < 2 ? [] : times.Values.ToArray();
    }
}
