using Microsoft.UI.Xaml.Controls.Primitives;
using System.Text.Json;

namespace Bili.Desktop;

internal enum QualitySelection
{
    Unavailable, Requested, Queued
}
internal sealed record VideoQuality(int Value, string Name, string Badge, bool Selected);

internal sealed partial class WebSurface
{
    async Task<string?> LiveQualityScript(string expression)
    {
        if (firstParty || disposed || View is not { } view || !view.Source.StartsWith(Document + "#", StringComparison.Ordinal))
            return null;
        try
        {
            return await view.ExecuteScriptAsync(expression);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
    }

    public async Task<List<VideoQuality>> QualitiesAsync()
    {
        var result = new List<VideoQuality>();
        var raw = !firstParty ? await LiveQualityScript("window.__biliLiveQuality?.choices()") : await MediaScriptAsync("""
            window.__biliDesktop?.listenQuality();
            Array.from(document.querySelectorAll('#bilibili-player .bpx-player-ctrl-quality-menu-item')).slice(0, 18).map(el => [
                el.dataset.value,
                el.querySelector('.bpx-player-ctrl-quality-text')?.textContent?.trim().slice(0,32) || (el.dataset.value === '0' ? '自动' : ''),
                el.querySelector('.bpx-player-ctrl-quality-badge')?.textContent?.trim().slice(0,16) || '',
                el.classList.contains('bpx-state-active')
            ])
            """);
        if (raw is not { Length: > 2 and < 12000 })
            return result;
        try
        {
            using var data = JsonDocument.Parse(raw);
            if (data.RootElement.ValueKind != JsonValueKind.Array)
                return result;
            foreach (var row in data.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 4 ||
                    !int.TryParse(row[0].ToString(), out int id) || id < 0 || id > (firstParty ? 999 : 99999) ||
                    row[1].ValueKind != JsonValueKind.String || row[2].ValueKind != JsonValueKind.String)
                    continue;
                string name = Catalog.Clean(row[1].GetString()!, 32);
                if (name != "")
                    result.Add(new(id, name, Catalog.Clean(row[2].GetString()!, 16), row[3].ValueKind == JsonValueKind.True));
            }
        }
        catch (JsonException) { return []; }
        return result;
    }
    // The page owns the menu and enforces login, subscription and availability.
    // The web player manages its own media requests.
    public async Task<QualitySelection> SelectQualityAsync(int value)
    {
        if (!firstParty)
            return value is > 0 and <= 99999 && await LiveQualityScript($"window.__biliLiveQuality?.select({value})") == "true"
                ? QualitySelection.Requested : QualitySelection.Unavailable;
        if (value is < 0 or > 999)
            return QualitySelection.Unavailable;
        return await MediaScriptAsync($"window.__biliDesktop?.selectQuality({value})") switch
        {
            "true" => QualitySelection.Requested,
            "\"queued\"" => QualitySelection.Queued,
            _ => QualitySelection.Unavailable
        };
    }
}

internal sealed partial class Shell
{
    Flyout? qualityFlyout;
    Button? qualityAction;
    string qualityText = "";
    int qualityRevision, qualityChoice;
    bool autoQualityApplied;
    int? qualityBeforeMini;
    static int AvailableQuality(int preferred, List<VideoQuality> options) =>
        PlaybackPolicy.Quality(preferred, options.Where(o => o.Badge == "" || o.Selected).Select(o => o.Value));
    void ResetQuality()
    {
        qualityRevision++;
        qualityChoice++;
        qualityBeforeMini = null;
        autoQualityApplied = false;
        qualityText = "";
    }
    void AdjustMiniQuality()
    {
        if (web is not { } current || now?.IsLive != false || !shownStream)
            return;
        bool low = miniMode && !IsPlayerFullScreen && prefs.Performance == PerformanceMode.Economy;
        if (low == qualityBeforeMini.HasValue)
            return;
        int stamp = ++qualityChoice;
        Safe(async () =>
        {
            var options = await current.QualitiesAsync();
            if (web != current || stamp != qualityChoice || closing || low != (miniMode && !IsPlayerFullScreen && prefs.Performance == PerformanceMode.Economy))
                return;
            var active = options.FirstOrDefault(o => o.Selected);
            if (active == null)
                return;
            int requested;
            if (low)
            {
                requested = AvailableQuality(PlaybackPolicy.VideoPreference(prefs, true), options);
                if (requested == 0 || active.Value == requested)
                    return;
                qualityBeforeMini = active.Value;
            }
            else
            {
                requested = AvailableQuality(qualityBeforeMini ?? 0, options);
                qualityBeforeMini = null;
            }
            if (requested != active.Value)
                await current.SelectQualityAsync(requested);
        });
    }
    async Task<VideoQuality?> ReadQualityAsync(WebSurface current)
    {
        int version = ++qualityRevision;
        var choices = await current.QualitiesAsync();
        if (current != web || closing || version != qualityRevision)
            return null;
        var value = choices.FirstOrDefault(q => q.Selected);
        if (value == null)
            return null;
        qualityText = value.Name;
        DrawQuality();
        if (shownStream && now?.IsLive == false && !autoQualityApplied && choices.Any(q => q.Value > 0))
        {
            autoQualityApplied = true;
            int requested = AvailableQuality(prefs.PreferredQuality, choices);
            if (miniCompact && prefs.Performance == PerformanceMode.Economy)
            {
                var reduced = AvailableQuality(16, choices);
                if (reduced > 0)
                {
                    qualityBeforeMini = requested;
                    requested = reduced;
                }
            }
            if (requested != value.Value && !siteControls)
                await current.SelectQualityAsync(requested);
        }
        return value;
    }
    static string DashLabel(int value) => value switch
    {
        80 => "1080P", 64 => "720P", 32 => "480P", 16 => "360P", _ => "自动"
    };
    void DrawQuality()
    {
        if (qualityAction == null)
            return;
        if (nativeStream?.Dash is { } dash)
        {
            qualityText = DashLabel(dash.Quality);
            deck?.SetNativeQuality(true);
        }
        string label = qualityText == "" ? "清晰度" : qualityText.StartsWith("自动", StringComparison.Ordinal) ? "自动" : ClipText(qualityText.Split(' ')[0], 8);
        qualityAction.Content = Text(label, 13, White, true);
        if (now?.IsLive == true)
            deck?.SetLiveQuality(qualityText != "");
        Help(qualityAction, qualityText == "" ? "选择清晰度" : "清晰度 · " + qualityText);
    }
    async Task ShowQualities(Button button)
    {
        var current = web;
        var dash = nativeStream?.Dash;
        if (!button.IsLoaded || now == null || qualityFlyout != null || current == null && dash == null)
            return;
        var qualities = current != null ? await current.QualitiesAsync() : dash!.Choices
            .Select(id => new VideoQuality(id, DashLabel(id), "", id == dash.Quality)).ToList();
        if (closing || !button.IsLoaded || current != web || now == null || qualityFlyout != null)
            return;
        if (qualities.Count == 0)
        {
            Toast("清晰度还未就绪，也可从播放器中选择");
            return;
        }
        var panel = Stack(3);
        panel.Width = 224;
        panel.RequestedTheme = Mode;
        panel.Children.Add(Text("清晰度", 15, Body, true));
        var fly = new Flyout { Content = panel, ShouldConstrainToRootBounds = false, Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        qualityFlyout = fly;
        fly.Closed += (_, _) => { if (qualityFlyout == fly) qualityFlyout = null; };
        foreach (var q in qualities)
        {
            var option = Btn(null, null, () =>
            {
                fly.Hide();
                if (current != web || closing)
                    return;
                if (current == null)
                {
                    if (now == null || nativeStream?.Dash != dash || media == null) return;
                    SetPreference(prefs with { PreferredQuality = q.Value });
                    if (!q.Selected)
                        OpenItem(now, RetryPosition(), keepWindow:true,
                            pauseOnOpen:media.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused);
                    return;
                }
                int choice = ++qualityChoice;
                autoQualityApplied = true;
                if (q.Badge.Contains("登录") && current.ProfileName == null)
                {
                    if (HasProfile && now is { } item)
                        OpenItem(item, RetryPosition(), keepWindow: true);
                    else
                        AccountClick(accountButton);
                    return;
                }
                Safe(async () =>
                {
                    var request = await current.SelectQualityAsync(q.Value);
                    if (current != web || closing || choice != qualityChoice)
                        return;
                    if (now?.IsLive == false && request != QualitySelection.Unavailable && (q.Badge == "" || q.Selected))
                    {
                        // A deliberate choice supersedes the temporary mini override.
                        qualityBeforeMini = null;
                        prefs = prefs with
                        {
                            PreferredQuality = q.Value
                        };
                        db.Save(prefs);
                    }
                    if (request == QualitySelection.Queued)
                    {
                        Toast("画质正在切换，完成后将恢复自动");
                        return;
                    }
                    if (request == QualitySelection.Unavailable)
                    {
                        if (current == web)
                            Toast("此档位已变化，请重新选择");
                        return;
                    }
                    // A site refresh can replace the entire quality menu while
                    // applying a choice. Reconcile once, using the actual selection.
                    await Task.Delay(1850);
                    if (current != web || closing || choice != qualityChoice)
                        return;
                    var selected = await ReadQualityAsync(current);
                    if (selected != null && selected.Value != q.Value && choice == qualityChoice && current == web && OnWatch)
                        Toast("B 站当前使用 " + selected.Name + "，可稍后重新选择");
                });
            }, q.Selected ? Accent : Body, q.Selected ? Mark : Clear, q.Name + (q.Badge.Length > 0 ? " · " + q.Badge : ""));
            option.HorizontalAlignment = Horizontal.Stretch;
            option.HorizontalContentAlignment = Horizontal.Stretch;
            var badge = q.Selected ? (FrameworkElement)Icon("Check", Accent, 16) : Text(q.Badge, 12, Subtle);
            option.Content = Split(Text(q.Name, 14, q.Selected ? Accent : Body, q.Selected), badge, 10);
            panel.Children.Add(option);
        }
        fly.ShowAt(button);
    }
}
