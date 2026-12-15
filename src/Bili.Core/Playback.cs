namespace Bili.Core;

public enum PerformanceMode
{
    Economy, Balanced, Smooth
}

/// <summary>Ordered by upcoming playback. The desktop can opt into local persistence.</summary>
public sealed class PlaybackQueue
{
    readonly List<Item> items = [];
    public IReadOnlyList<Item> Items
    {
        get;
    }
    public PlaybackQueue() => Items = items.AsReadOnly();
    public int Count => items.Count;
    public event Action? Changed;
    static bool SamePart(Item a, Item b) => a.Kind == b.Kind && a.Id == b.Id && a.Page == b.Page;

    public bool Put(Item item, bool next = false)
    {
        if (item.Kind is not (MediaKind.Video or MediaKind.File))
            return false;
        int existing = items.FindIndex(i => SamePart(i, item));
        if (existing >= 0 && (!next || existing == 0))
            return false;
        if (existing >= 0)
            items.RemoveAt(existing);
        if (items.Count >= 300)
            return false;
        items.Insert(next ? 0 : items.Count, item);
        Changed?.Invoke();
        return true;
    }
    public bool Move(int from, int to)
    {
        if ((uint)from >= items.Count || (uint)to >= items.Count || from == to)
            return false;
        var moved = items[from];
        items.RemoveAt(from);
        items.Insert(to, moved);
        Changed?.Invoke();
        return true;
    }
    public bool ApplyOrder(IReadOnlyList<Item> order)
    {
        if (order.Count != items.Count)
            return false;
        var originals = items.ToDictionary(i => i.PartKey);
        var sorted = new List<Item>(order.Count);
        foreach (var proposed in order)
        {
            if (!originals.Remove(proposed.PartKey, out var original))
                return false;
            sorted.Add(original);
        }
        items.Clear();
        items.AddRange(sorted);
        Changed?.Invoke();
        return true;
    }
    public bool Remove(Item item)
    {
        if (items.RemoveAll(i => SamePart(i, item)) == 0) return false;
        Changed?.Invoke();
        return true;
    }
    public void Clear()
    {
        if (items.Count == 0) return;
        items.Clear();
        Changed?.Invoke();
    }
    public Item? Next(Item item, bool allowParts)
    {
        if (items.FirstOrDefault(i => !SamePart(i, item)) is { } choice)
            return choice;
        if (!allowParts || item.Kind != MediaKind.Video)
            return null;
        var part = item.Parts.FirstOrDefault(p => p.Number == item.Page + 1);
        return part == null ? null : item.AtPage(part.Number);
    }
}

public static class PlaybackPolicy
{
    public static Item? After(IReadOnlyList<Item> ordered, Item current)
    {
        for (int i = 0; i + 1 < ordered.Count; i++)
            if (ordered[i].Kind == current.Kind && ordered[i].Id == current.Id)
                return ordered[i + 1];
        return null;
    }

    public static bool NearEnd(double position, double duration) =>
        duration is > 0 and <= 604800 && position >= duration * .5 && position < duration && duration - position <= 12;
    public static bool ValidSpeed(double value) => value is .5 or .75 or 1 or 1.25 or 1.5 or 1.75 or 2 or 2.5 or 3;
    public static int Resume(int? requested, int saved, double duration) =>
        requested is >= 0 ? Math.Min(requested.Value, 604800) :
        saved is > 1 and <= 604800 && (duration <= 0 || saved < duration - 3) ? saved : 0;
    public static int Retry(double position, int original) =>
        position is >= 1 and <= 604800 ? (int)position : original;
    public static int Progress(double position, double duration)
    {
        if (position is not (>= 1 and <= 604800) || duration is not (> 0 and <= 604800) || position > duration + 1)
            return 0;
        return position >= duration - Math.Min(3, duration * .1) ? -1 : (int)position;
    }
    public static int Quality(int preferred, IEnumerable<int> available) =>
        preferred == 0 ? 0 : available.Where(q => q is > 0 and <= 999 && (preferred == -1 || q <= preferred)).DefaultIfEmpty().Max();
    public static int VideoPreference(Preferences prefs, bool mini) =>
        mini && prefs.Performance == PerformanceMode.Economy ? 16 : prefs.PreferredQuality;
    public static bool Comments(Preferences prefs, bool live, bool minimal) =>
        prefs.Performance != PerformanceMode.Economy && (live ? !minimal && prefs.LiveDanmaku : prefs.VideoDanmaku);
    public static bool LowLive(Preferences prefs, bool minimal, bool mini) =>
        minimal && prefs.MinimalEconomy || mini && prefs.Performance == PerformanceMode.Economy;
    public static int Fade(Preferences prefs, bool animationsEnabled) =>
        !animationsEnabled || prefs.Performance == PerformanceMode.Economy ? 0 :
        prefs.Performance == PerformanceMode.Smooth ? 190 : 120;
    public static int ThumbnailWidth(Preferences prefs, double width, double scale, int limit)
    {
        if (!(width > 0) || !(scale > 0))
            return limit;
        double factor = prefs.Performance == PerformanceMode.Smooth ? 1.2 : 1;
        return (int)Math.Min(limit, Math.Max(64, Math.Ceiling(width * scale * factor / 16) * 16));
    }
    public static double Preload(Preferences prefs) => prefs.Performance switch
    {
        PerformanceMode.Economy => 0,
        PerformanceMode.Smooth => 2.4,
        _ => 1.1
    };
    public static int DoubleTap(double horizontal, bool edges) =>
        !edges ? 0 : horizontal < .3 ? -10 : horizontal > .7 ? 10 : 0;
}
