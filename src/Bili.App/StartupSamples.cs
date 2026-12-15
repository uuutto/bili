#if BILI_QA
using System.Diagnostics;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    // Exercise the real web player with identical local media. Alternate
    // immediate opens with a short mouse-down interval before activation.
    async Task StartupSamples()
    {
        mutedForCheck = true;
        foreground = true;
        var clip = new Item { Kind = MediaKind.Video, Id = "av90210", Title = "本机起播对照" };
        foreach (bool press in new[] { false, true, true, false, false, true, true, false, false, true })
        {
            AssertQA(!standby.Occupied && now == null && web == null, "sample starts without a retained player");
            var start = Stopwatch.StartNew();
            if (press)
            {
                ConsiderPlayer(pageHost, clip, pressed: true);
                await Task.Delay(80);
            }
            long lead = start.ElapsedMilliseconds;
            OpenItem(clip);
            await Until(() => shownStream && web is { Visible: true } && timing.Motion >= 0, 14000);
            var t = timing;
            LogTest($"Sample press={press} lead={lead} controller={t.Controller} nav={t.Navigation} frame={t.Frame} visible={t.Visible} motion={t.Motion}");
            AssertQA(t.Navigation >= 0 && t.Visible >= t.Navigation && t.Motion >= t.Visible && now?.Id == FixtureVideo.Id,
                "resolved sample is displayed and advances in the expected player");
            await CheckMotion("in the local startup comparison");
            EndPlayback();
            await standby.DrainAsync();
            await Task.Delay(850);
            foreground = true;
        }
    }
}
#endif
