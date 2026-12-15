#if BILI_QA
using System.Diagnostics;
using Windows.Foundation;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    public bool InsidePlayerWindow => controller is { IsVisible: true } c &&
        c.Bounds.Right > 0 && c.Bounds.Bottom > 0;
}

internal sealed partial class Shell
{
    async Task FirstPaintChecks()
    {
        mutedForCheck = true;
        var first = UsingOfflinePlayer ? FixtureVideo : new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "首帧测试" };
        OpenItem(first);
        await Until(() => web?.View != null, 20000);
        await ObserveStartup("cold");
        var current = web!;
        current.View!.Reload();
        await Until(() => !current.InsidePlayerWindow || playerWork == null, 5500);
        AssertQA(!current.InsidePlayerWindow && current == web, "reloading a video conceals the new page before painting");
        await ObserveStartup("reload");
        var next = now!.Parts.Length > 1 ? now.AtPage(2) : List.Items.First(i => i.Id != first.Id && i.EmbedAllowed);
        OpenItem(first);
        await Until(() => web?.View != null, 19000);
        var abandoned = web!;
        AssertQA(!abandoned.InsidePlayerWindow, "the abandoned navigation starts behind the loading panel");
        OpenItem(next);
        await Until(() => web?.View != null, 20000);
        AssertQA(abandoned.View == null && now?.PartKey == next.PartKey, "switching during load closes the obsolete player");
        var previousPicture = PictureInWindow(screen!);
        AppWindow.Resize(new SizeInt32((int)(855 * Scale), (int)(670 * Scale)));
        await ObserveStartup("switch-resize", previousPicture);
    }

    Rect PictureInWindow(FrameworkElement picture) => picture.TransformToVisual(Content)
        .TransformBounds(new Rect(0, 0, picture.ActualWidth, picture.ActualHeight));

    async Task ObserveStartup(string phase, Rect? previousPicture = null)
    {
        LogTest("Presentation " + phase);
        var host = web!;
        var timer = Stopwatch.StartNew();
        int exposed = 0, unfitVisible = 0, pending = 0, observed = 0;
        long firstReveal = 0;
        double firstTime = -1;
        bool sampledLoading = false, siteLayout = false;
        string? last = null;
        while (timer.ElapsedMilliseconds < 21000 && web == host)
        {
            bool displayed = host.InsidePlayerWindow;
            if (displayed && firstReveal == 0)
            {
                firstReveal = timer.ElapsedMilliseconds;
                var time = await host.ProbePlayer("document.querySelector('#bilibili-player video,#bilibili-player bwp-video')?.currentTime");
                firstTime = double.Parse(time!, System.Globalization.CultureInfo.InvariantCulture);
                LogTest(FormattableString.Invariant($"First visible video time {firstTime:0.000}"));
            }
            string state = await host.ProbePlayer("""
                (() => {
                    const c=document.querySelector('#bilibili-player .bpx-player-container');
                    const v=document.querySelector('#bilibili-player video,#bilibili-player bwp-video');
                    const r=v?.getBoundingClientRect();
                    const player=document.getElementById('bilibili-player');
                    const w=innerWidth,h=innerHeight;
                    const onTop=!!player && [[3,3],[w-4,3],[3,h-4],[w-4,h-4],[w/2,h/2]]
                      .every(([x,y])=>player.contains(document.elementFromPoint(x,y)));
                    const fitted=r && Math.abs(r.top)<3 && Math.abs(r.left)<3 && r.width>=w-3 && r.height>=h-3 && onTop;
                    const dialog=[...document.querySelectorAll('.bili-mini-mask, .bili-mini-login, [role=dialog][aria-modal=true]')]
                        .some(e=>e.getClientRects().length>0 && getComputedStyle(e).visibility!=='hidden');
                    const mode = document.getElementById('bili-first-layout') ? 'initial' : c?.dataset.screen;
                    return [dialog?'prompt':fitted?'fit':'page', document.readyState, mode,
                            v?.readyState, innerWidth,innerHeight, Math.round(r?.left||0),Math.round(r?.top||0),
                            Math.round(r?.width||0),Math.round(r?.height||0)];
                })()
                """) ?? "loading";
            var key = $"{displayed}/{shownStream} {state}";
            if (last != key)
            {
                LogTest($"{timer.ElapsedMilliseconds}ms visible/ready {key}");
                last = key;
            }
            if (displayed)
            {
                observed++;
                if (state.Contains("\"web\"", StringComparison.Ordinal))
                    siteLayout = true;
            }
            if (!shownStream)
            {
                pending++;
                if (displayed)
                    exposed++;
            }
            if (state.StartsWith("[\"page\"", StringComparison.Ordinal))
            {
                if (displayed)
                    unfitVisible++;
                else if (!sampledLoading && screen is { IsLoaded: true } area)
                {
                    var current = PictureInWindow(area);
                    var visible = current;
                    if (previousPicture is { } old)
                    {
                        // XAML can still paint the wide sidebar for one frame
                        // while the narrower layout is already measurable. Both
                        // locations must be inside the client and inside video.
                        visible.Intersect(old);
                        var size = AppWindow.ClientSize;
                        visible.Intersect(new Rect(0, 0, size.Width / Scale, size.Height / Scale));
                        LogTest($"Resize x ranges {old.X * Scale:F0}-{old.Right * Scale:F0} to {current.X * Scale:F0}-{current.Right * Scale:F0}, shared {visible.Left * Scale:F0}-{visible.Right * Scale:F0}");
                    }
                    var region = new Rect(visible.X + visible.Width * .12, visible.Y + visible.Height * .06,
                        visible.Width * .76, visible.Height * .18);
                    var sample = await WindowChecks.Read(this, (FrameworkElement)Content, region);
                    if (sample.LightRight >= 0)
                        LogTest($"Light x range {sample.LightLeft}-{sample.LightRight}");
                    if (!host.InsidePlayerWindow)
                    {
                        LogTest("Window during page layout " + sample);
                        sampledLoading = true;
                        if (PosterVisible())
                            AssertQA(!host.InsidePlayerWindow && sample.Light < 2, "native dimmed poster conceals the loading page");
                        else
                            AssertQA(sample.Dark >= 96 && sample.Light < 2, "only the native loading background is visible above the progress ring");
                    }
                }
            }
            if (shownStream && displayed && siteLayout && timer.ElapsedMilliseconds > firstReveal + 2650)
                break;
            await Task.Delay(22);
        }
        LogTest($"Loading samples {pending} visible before ready {exposed} visible unfitted {unfitVisible}");
        LogTest($"Visible samples {observed} with center and corner hit tests");
        AssertQA(shownStream && host.InsidePlayerWindow, "the first-party player is presented");
        AssertQA(siteLayout, "the official controls take over after the initial layout");
        AssertQA(pending > 0 && exposed == 0 && unfitVisible == 0, "the page never enters the video slot before it fills the viewport");
        if (phase == "cold")
            AssertQA(firstTime is >= 0 and < .65, "opening presentation keeps the beginning of the video");
        if (host.PromptVisible && host.Paused)
            LogTest("Official prompt visible, motion requires user action");
        await CheckMotion("after presentation");
        await CheckVideoPicture(this, screen!, "first presentation");
    }
}
#endif
