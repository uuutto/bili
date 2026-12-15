using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Bili.Core;

public enum MediaKind
{
    Video, Live, File, Post
}
public enum FilterLevel
{
    Standard, Strict, Off
}
public enum SidebarMode
{
    Auto, Wide, Compact, Hidden
}
public enum Brightness
{
    Auto, Light, Dark
}
public enum PageId
{
    Home, Live, Later, History, Cache, Rules, Settings, Dynamics, Popular, Ranking
}
public enum JobState
{
    Queued, Downloading, Paused, Verifying, Completed, Failed, Missing, Expired
}

public sealed record Part(int Number, long Cid, string Title, int Duration);
public sealed record Item
{
    public required MediaKind Kind
    {
        get; init;
    }
    public required string Id
    {
        get; init;
    }
    public required string Title
    {
        get; init;
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public Series? Collection { get; init; }
    public int Rank
    {
        get; init;
    }
    public string Author { get; init; } = "";
    public long Aid { get; init; }
    public int Copyright { get; init; }
    public long AuthorId
    {
        get; init;
    }
    public string Section { get; init; } = "";
    public string Cover { get; init; } = "";
    public string Description { get; init; } = "";
    public int Duration
    {
        get; init;
    }
    public int Page { get; init; } = 1;
    public long Created
    {
        get; init;
    }
    public long Views
    {
        get; init;
    }
    public bool? OnAir
    {
        get; init;
    }
    public bool Promotion
    {
        get; init;
    }
    public bool Partnership
    {
        get; init;
    }
    public bool EmbedAllowed { get; init; } = true;
    public bool AllowFilter { get; init; } = true;
    public Part[] Parts { get; init; } = [];
    public string? SourceFile
    {
        get; init;
    }
    public bool IsLive => Kind == MediaKind.Live;
    public string Key => $"{Kind}:{Id}";
    public string PartKey => $"{Key}:{Page}";
    public string? PublicUrl => Kind switch
    {
        MediaKind.Post when Address.PostId(Id) => $"https://t.bilibili.com/{Id}",
        MediaKind.Live when Address.Room(Id) => $"https://live.bilibili.com/{Id}",
        MediaKind.Video when Address.Bv(Id) || Address.Av(Id) => $"https://www.bilibili.com/video/{Id}/" + (Page == 1 ? "" : $"?p={Page}"),
        _ => null
    };
    public Item AtPage(int page)
    {
        var part = Parts.FirstOrDefault(t => t.Number == page);
        return this with
        {
            Page = Math.Max(page, 1),
            Duration = part?.Duration ?? Duration
        };
    }
    public static Item Local(string path, string? name = null)
    {
        var full = Path.GetFullPath(path);
        return new Item { Kind = MediaKind.File, Id = Address.Hash(full.ToUpperInvariant())[..24], SourceFile = full, Title = name ?? Path.GetFileNameWithoutExtension(full), Author = "本机视频", Section = "本地" };
    }
}

public sealed record MiniBounds(string Monitor, double Width, double Height, double X, double Y);

public sealed record Preferences
{
    public PageId[] NavOrder { get; init; } = [];
    public PageId[] HiddenLinks { get; init; } = [];
    public bool Glass { get; init; }
    public bool BlackPaper { get; init; }
    public string AccentHex { get; init; } = "";
    public int CardColumns { get; init; }
    public int CardSpace { get; init; } = 1;
    public bool KeepSearch { get; init; }
    public string[] RecentTerms { get; init; } = [];
    public string Palette { get; init; } = "mint";
    public Brightness Brightness { get; init; } = Brightness.Auto;
    public SidebarMode Sidebar { get; init; } = SidebarMode.Auto;
    public SidebarMode FoldTo { get; init; } = SidebarMode.Compact;
    public FilterLevel Filtering { get; init; } = FilterLevel.Standard;
    public string[] Words { get; init; } = [];
    public string[] DescriptionWords { get; init; } = [];
    public string[] HiddenVideos { get; init; } = [];
    public long[] TrustedAuthors { get; init; } = [];
    public long[] BlockedAuthors { get; init; } = [];
    public string[] Exceptions { get; init; } = [];
    public bool MinimalLive
    {
        get; init;
    }
    public bool LiveDanmaku { get; init; } = true;
    public bool VideoDanmaku
    {
        get; init;
    }
    public bool Muted
    {
        get; init;
    }
    public PerformanceMode Performance { get; init; } = PerformanceMode.Balanced;
    public bool NativeVod { get; init; } = true;
    public bool ResumePlayback { get; init; } = true;
    public bool ShowContinue { get; init; } = true;
    public bool RememberQueue { get; init; }
    public bool PrepareNext { get; init; } = true;
    public int SeekSeconds { get; init; } = 5;
    public int[] ShortcutKeys { get; init; } = PlaybackKeys.Defaults;
    public bool AutoCollections { get; init; } = true;
    public bool AutoLater { get; init; } = true;
    public bool AutoParts { get; init; } = true;
    public bool EdgeSeek
    {
        get; init;
    }
    public bool MouseHold { get; init; } = true;
    public double HoldRate { get; init; } = 2;
    public bool HoldSpeed { get; init; } = true;
    public bool BackgroundLive { get; init; }
    public bool MinimalEconomy { get; init; } = true;
    public double Speed { get; init; } = 1;
    public int Volume { get; init; } = -1;
    public int PreferredQuality
    {
        get; init;
    }
    public bool SyncNativeHistory { get; init; } = true;
    public bool StoreHistory { get; init; } = true;
    public bool Pin { get; init; } = true;
    public bool SmartMini { get; init; } = true;
    public bool SeekPreview { get; init; } = true;
    public MiniBounds[] MiniScreens { get; init; } = [];
    public int MiniOpacity { get; init; } = 100;
    public double MiniAspect { get; init; }
    public double MiniWidth { get; init; } = 344;
    public double MiniHeight { get; init; }
    public double MiniX { get; init; } = -1;
    public double MiniY { get; init; } = -1;
    public string Monitor { get; init; } = "";
    public int QuotaGiB { get; init; } = 20;
    public int LimitMiBs
    {
        get; init;
    }
    public bool StartLocal
    {
        get; init;
    }
    public long Quota => Math.Clamp(QuotaGiB, 1, 500) * 1024L * 1024 * 1024;
    public static SidebarMode Resolve(SidebarMode mode, double width) => mode != SidebarMode.Auto ? mode : width switch
    {
        >= 926 => SidebarMode.Wide,
        >= 650 => SidebarMode.Compact,
        _ => SidebarMode.Hidden
    };
}

public sealed record Target(MediaKind Kind, string Id, int Page = 1, int? Seconds = null);
public static partial class Address
{
    [GeneratedRegex(@"^BV[A-Za-z0-9]{10}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BvRe();
    [GeneratedRegex(@"^av[1-9]\d{0,17}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AvRe();
    [GeneratedRegex(@"^[1-9][0-9]{0,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoomRe();
    public static bool PostId(string id) => id.Length is > 0 and <= 30 && id[0] != '0' && id.All(char.IsAsciiDigit);
    public static bool Room(string id) => RoomRe().IsMatch(id);
    static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".wmv", ".mov", ".mkv", ".webm", ".avi" };
    public static bool VideoFile(string path) => VideoExtensions.Contains(Path.GetExtension(path));
    public static bool Bv(string id) => BvRe().IsMatch(id);
    public static bool Av(string id) => AvRe().IsMatch(id);
    public static bool IsBili(Uri u) => u.Scheme is "http" or "https" && u.IsDefaultPort && string.IsNullOrEmpty(u.UserInfo)
        && (u.IdnHost is "bilibili.com" or "b23.tv" || u.IdnHost.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase));
    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static bool IsImageUrl(string? s, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(s))
            return false;
        if (s.StartsWith("//"))
            s = "https:" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var address) || !address.IsDefaultPort || address.UserInfo != "" ||
            address.Scheme is not ("http" or "https") ||
            !(address.IdnHost.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase)
             || address.IdnHost.EndsWith(".biliimg.com", StringComparison.OrdinalIgnoreCase)
             || address.IdnHost.EndsWith(".bilivideo.com", StringComparison.OrdinalIgnoreCase)))
            return false;
        uri = new UriBuilder(address) { Scheme = "https", Port = -1 }.Uri;
        return true;
    }
    public static string Image(string? s) => IsImageUrl(s, out var uri) ? uri.AbsoluteUri : "";
    [GeneratedRegex("""(?:^|[\s】（「，：])((?:https?://)?(?:www\.bilibili\.com/video|m\.bilibili\.com/video|live\.bilibili\.com|b23\.tv)/[^\s<>"'】），。！？、]+)""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ShareText();
    public static string ExtractInput(string raw)
    {
        string input = raw.Trim();
        if (input.Length > 2048 || Uri.TryCreate(input, UriKind.Absolute, out _))
            return input;
        var match = ShareText().Match(input);
        if (!match.Success)
            return input;
        var link = match.Groups[1].Value;
        return link.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? link : "https://" + link;
    }
    public static bool TryParse(string raw, bool live, [NotNullWhen(true)] out Target? target)
    {
        target = null;
        var input = ExtractInput(raw);
        if (input.Length is < 1 or > 2048)
            return false;
        var id = input;
        int p = 1;
        int? t = null;
        if (input.StartsWith("www.bilibili.com/", StringComparison.OrdinalIgnoreCase) || input.StartsWith("live.bilibili.com/", StringComparison.OrdinalIgnoreCase) || input.StartsWith("m.bilibili.com/", StringComparison.OrdinalIgnoreCase))
            input = "https://" + input;
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            if (!IsBili(uri))
                return false;
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (uri.IdnHost == "live.bilibili.com")
            {
                live = true;
                id = parts.FirstOrDefault(Room) ?? "";
            }
            else if (parts.Length >= 2 && parts[0].Equals("video", StringComparison.OrdinalIgnoreCase))
            {
                live = false;
                id = parts[1];
            }
            else
                return false;
            foreach (var entry in uri.Query.TrimStart('?').Split('&'))
            {
                var pair = entry.Split('=', 2);
                if (pair.Length == 2 && int.TryParse(pair[1], out int number))
                {
                    if (pair[0] == "p")
                        p = Math.Clamp(number, 1, 9999);
                    if (pair[0] == "t" && number >= 0)
                        t = Math.Clamp(number, 0, 604800);
                }
            }
        }
        if (Bv(id))
            target = new Target(MediaKind.Video, "BV" + id[2..], p, t);
        else if (Av(id))
            target = new Target(MediaKind.Video, id.ToLowerInvariant(), p, t);
        else if (live && Room(id))
            target = new Target(MediaKind.Live, id);
        return target != null;
    }
    public static string Watch(Item item, int? seconds = null)
    {
        if (item.Kind != MediaKind.Video || item.PublicUrl is not string url || item.Page < 1)
            throw new InvalidOperationException("视频地址无效。");
        return seconds is not >= 0 ? url : url + (url.Contains('?') ? "&" : "?") + "t=" + Math.Min(seconds.Value, 604800);
    }
    public static bool VideoPage(string url) => AccountStatus.IsHost(url, "www.bilibili.com") &&
        new Uri(url).AbsolutePath.TrimEnd('/').Split('/') is ["", "video", var id] && (Bv(id) || Av(id));

    public static string Embed(Item item, bool muted, bool danmaku)
    {
        if (!item.IsLive || !item.EmbedAllowed || item.PublicUrl == null)
            throw new InvalidOperationException("来源未提供可嵌入的播放器");
        string dm = danmaku ? "1" : "0", mute = muted ? "1" : "0";
        return $"https://www.bilibili.com/blackboard/live/live-activity-player.html?cid={item.Id}&sendpanel=0&send=0&quality=1&entrance=1&reload=1&danmaku={dm}&mute={mute}&enableCtrlUI=1";
    }
}

public static class Display
{
    public static string Number(long n) => n switch { >= 100000000 => (n / 100000000d).ToString("0.#") + "亿", >= 10000 => (n / 10000d).ToString("0.#") + "万", _ => n.ToString() };
    public static string Duration(int seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return (ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:" : "") + $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
    public static string Bytes(long bytes) => bytes switch
    {
        < 0 => "未知",
        < 1024 => $"{bytes} B",
        < 1048576 => $"{bytes / 1024d:0.#} KB",
        < 1073741824 => $"{bytes / 1048576d:0.#} MB",
        _ => $"{bytes / 1073741824d:0.##} GB"
    };
    public static string Age(long unix)
    {
        if (unix <= 0 || unix > 253402300799L)
            return "";
        var point = DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();
        var age = DateTimeOffset.Now - point;
        return age.TotalMinutes < 1 ? "刚刚" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} 分钟前" : age.TotalDays < 1 ? $"{(int)age.TotalHours} 小时前" : age.TotalDays < 7 ? $"{(int)age.TotalDays} 天前" : point.ToString(point.Year == DateTime.Now.Year ? "M 月 d 日" : "yyyy-MM-dd");
    }
    public static string SafeName(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string(input.Where(c => !char.IsControl(c) && !invalid.Contains(c) && c is not ('/' or '\\' or ':' or '*' or '?' or '<' or '>' or '"' or '|')).ToArray()).Trim().TrimEnd('.', ' ');
        s = new StringInfo(s).LengthInTextElements > 80 ? new StringInfo(s).SubstringByTextElements(0, 80) : s;
        if (s.Length > 110)
            s = s[..(char.IsHighSurrogate(s[109]) ? 109 : 110)].TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(s))
            s = "bili";
        if (Regex.IsMatch(s, @"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase))
            s = "_" + s;
        return s;
    }
}
