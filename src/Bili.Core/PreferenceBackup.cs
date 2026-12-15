using System.Text.Json;

namespace Bili.Core;

public static class PreferenceBackup
{
    sealed record Settings(string Format, Preferences Options);
    public static byte[] Encode(Preferences p)
    {
        var clean = p with
        {
            RecentTerms = [], KeepSearch = false, MiniScreens = [], Monitor = "",
            MiniX = -1, MiniY = -1, Volume = -1, RememberQueue = false, SyncNativeHistory = false, StoreHistory = false
        };
        return JsonSerializer.SerializeToUtf8Bytes(new Settings("bili.settings.v1", clean), new JsonSerializerOptions { WriteIndented = true });
    }

    public static Preferences Decode(byte[] bytes, Preferences local)
    {
        if (bytes.Length is < 2 or > 1048576) throw new InvalidDataException("配置文件大小不符合要求");
        var data = JsonSerializer.Deserialize<Settings>(bytes);
        static bool Valid(string[]? values) => values is { Length: <= 5000 } && values.All(v => v is { Length: > 0 and <= 256 });
        if (data is not { Format: "bili.settings.v1", Options: { } p } ||
            !Valid(p.Words) || !Valid(p.DescriptionWords) || !Valid(p.HiddenVideos) || !Valid(p.Exceptions) ||
            p.BlockedAuthors is not { Length: <= 5000 } || p.TrustedAuthors is not { Length: <= 5000 } ||
            p.NavOrder is not { Length: <= 12 } || p.HiddenLinks is not { Length: <= 12 } ||
            !p.NavOrder.Concat(p.HiddenLinks).All(v => Enum.IsDefined(v)) ||
            !Enum.IsDefined(p.Performance) || !Enum.IsDefined(p.Filtering) || !Enum.IsDefined(p.Brightness) ||
            !Enum.IsDefined(p.Sidebar) || !Enum.IsDefined(p.FoldTo) || !PlaybackKeys.Valid(p.ShortcutKeys) ||
            !PlaybackKeys.Steps.Contains(p.SeekSeconds) || !PlaybackPolicy.ValidSpeed(p.Speed) ||
            p.HoldRate is not (1.5 or 2 or 2.5 or 3) || p.Palette is not { Length: > 0 and <= 32 } ||
            p.AccentHex is not { Length: 0 or 6 } || !p.AccentHex.All(char.IsAsciiHexDigit) ||
            p.CardSpace is < 0 or > 2 || p.CardColumns is < 0 or > 6 || p.PreferredQuality is < -1 or > 999)
            throw new InvalidDataException("文件格式或设置值无效");
        return p with
        {
            SyncNativeHistory = local.SyncNativeHistory, StoreHistory = local.StoreHistory, RememberQueue = local.RememberQueue, KeepSearch = local.KeepSearch,
            RecentTerms = local.RecentTerms, Volume = local.Volume, Monitor = local.Monitor, MiniScreens = local.MiniScreens,
            MiniX = local.MiniX, MiniY = local.MiniY, MiniWidth = local.MiniWidth, MiniHeight = local.MiniHeight,
            MiniOpacity = local.MiniOpacity, MiniAspect = local.MiniAspect, QuotaGiB = local.QuotaGiB, LimitMiBs = local.LimitMiBs
        };
    }
}
