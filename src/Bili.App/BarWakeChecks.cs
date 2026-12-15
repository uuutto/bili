#if BILI_QA
using System.Runtime.InteropServices;
using Windows.Foundation;

namespace Bili.Desktop;

internal static partial class PointerChecks
{
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    // Supply screen coordinates only on the isolated desktop. Never move the user's cursor.
    internal static PointInt32? SampleCursor;
    internal static PointInt32 At(Window window, FrameworkElement area, double x, double y)
    {
        var at = area.TransformToVisual(window.Content).TransformPoint(new Point(x * area.ActualWidth, y * area.ActualHeight));
        var scale = area.XamlRoot.RasterizationScale;
        var point = new PointI { X = (int)Math.Round(at.X * scale), Y = (int)Math.Round(at.Y * scale) };
        if (!ClientToScreen(WindowNative.GetWindowHandle(window), ref point))
            throw new Exception("cannot locate the current player");
        return new PointInt32(point.X, point.Y);
    }
    internal static string InspectOverlay(Window owner, double x, double y, out bool owned)
    {
        var root = WindowNative.GetWindowHandle(owner);
        double scale = owner.Content.XamlRoot.RasterizationScale;
        var point = new PointI { X = (int)Math.Round(x * scale), Y = (int)Math.Round(y * scale) };
        if (!ClientToScreen(root, ref point))
            throw new Exception("test window has no client origin");
        var hit = WindowFromPoint(point);
        GetWindowThreadProcessId(hit, out uint pid);
        owned = hit != 0 && pid == Environment.ProcessId && IsWindowVisible(hit) && GetAncestor(hit, 2) != root;
        return $"at {point.X},{point.Y} hit={Name(hit)} root={Name(GetAncestor(hit, 2))} belongs={owned} child={IsChild(root,hit)}";
    }
}

internal sealed partial class Shell
{
    async Task WakeChecks(string scenario)
    {
        mutedForCheck = true;
        bool live = scenario == "wake-live";
        if (live)
        {
            Navigate(PageId.Live);
            await Until(() => !fetching, 25000);
            OpenItem(List.Items.First(i => i.EmbedAllowed && i.OnAir != false));
        }
        else if (scenario == "wake-sample")
            await FixtureStart();
        else
            OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "控制栏唤回验证" });
        // Live frames can be visible for longer than the idle delay before
        // their audio element is ready. Check initial display independently.
        await Until(() => shownStream && web is { Visible: true } && screenPopup?.IsOpen == true && deck?.Root.IsLoaded == true, 30000);
        var host = web!;
        var revision = generation;
        async Task<bool> Inspect(string stage)
        {
            await Task.Delay(240);
            var root = deck!.Root;
            var play = deck.Play;
            bool loaded = screenPopup?.IsOpen == true && root.IsLoaded && play.IsLoaded && play.IsEnabled;
            string hit = "absent";
            if (loaded)
            {
                var center = play.TransformToVisual(root).TransformPoint(new Point(play.ActualWidth / 2, play.ActualHeight / 2));
                hit = PointerChecks.InspectOverlay(miniMode ? mini! : this, screenPopup!.HorizontalOffset + center.X,
                    screenPopup.VerticalOffset + center.Y, out var owned);
                loaded &= owned;
            }
            LogTest($"{stage} open={screenPopup?.IsOpen} loaded={root.IsLoaded} size={root.ActualWidth:F1}x{root.ActualHeight:F1} {hit}");
            return loaded;
        }
        async Task Wake(double x, double y, string stage)
        {
            await Until(() => screenPopup?.IsOpen == false, 5400);
            var parent = miniMode ? (Window)mini! : this;
            var area = miniMode ? mini!.Surface : screen!;
            long sent = Environment.TickCount64;
            LogTest($"Idle {stage} " + PointerChecks.Send(parent, area, x, y, 0x200));
            await Until(() => screenPopup?.IsOpen == true && deck!.Root.IsLoaded, 1800);
            LogTest($"Reopened {stage} after {Environment.TickCount64 - sent} ms (80 ms sampling)");
            bool reachable = await Inspect(stage);
            AssertQA(reachable && host == web && revision == generation, "a pointer move brings a usable toolbar above " + stage);
            AssertQA(screenPointer?.IsEnabled == false, "web input stops native checks in " + stage);
            if (stage == "window again")
                await Capture("reopened", deck!.Root);
            var speaker = deck!.Sound;
            bool before = host.IsQuiet;
            InvokeButton(speaker);
            await Until(() => host.IsQuiet != before, 3000);
            AssertQA(host.IsQuiet != before, "reopened volume button acts on the same player in " + stage);
        }

        async Task NativeWake(string stage)
        {
            var owner = miniMode ? (Window)mini! : this;
            var area = miniMode ? mini!.Surface : screen!;
            PointerChecks.SampleCursor = PointerChecks.At(owner, area, .5, .42);
            await Until(() => screenPopup?.IsOpen == false, 5400);
            await Task.Delay(460);
            AssertQA(screenPopup?.IsOpen == false, "a parked cursor stays idle in " + stage);
            PointerChecks.SampleCursor = PointerChecks.At(owner, area, .5, -.08);
            await Task.Delay(460);
            AssertQA(screenPopup?.IsOpen == false, "motion outside the picture is ignored in " + stage);
            if (!miniMode)
            {
                var block = new Microsoft.UI.Xaml.Controls.Primitives.Popup
                {
                    XamlRoot = area.XamlRoot,
                    ShouldConstrainToRootBounds = false,
                    Child = new Border { Width = 120, Height = 80, Background = Black }
                };
                var origin = area.TransformToVisual(owner.Content).TransformPoint(new Point(area.ActualWidth / 2, area.ActualHeight / 2));
                block.HorizontalOffset = origin.X - 60;
                block.VerticalOffset = origin.Y - 40;
                block.IsOpen = true;
                await Task.Delay(260);
                PointerChecks.SampleCursor = PointerChecks.At(owner, area, .5, .5);
                await Task.Delay(380);
                AssertQA(screenPopup?.IsOpen == false, "an overlapping popup prevents native wake");
                block.IsOpen = false;
                await Task.Delay(160);
                var presenter = (OverlappedPresenter)AppWindow.Presenter;
                presenter.Minimize();
                await Until(() => screenPointer?.IsEnabled == false, 3000);
                AssertQA(screenPopup?.IsOpen == false, "minimizing stops cursor checks");
                presenter.Restore();
                await Until(() => screenPointer?.IsEnabled == true, 3000);
                AssertQA(host.Paused && !screenPopup!.IsOpen, "returning to paused video resumes movement detection");
            }
            PointerChecks.SampleCursor = PointerChecks.At(owner, area, .56, .27);
            await Task.Delay(340);
            AssertQA(await Inspect(stage) && host == web && revision == generation, "native movement alone wakes controls in " + stage);
            await Capture(miniMode ? "reopened-mini" : "reopened-paused", deck!.Root);
        }

        AssertQA(await Inspect("initial"), "controls initially appear over the picture");
        await Until(() => host.SoundReady, 30000);
        await Wake(.39, .46, "window");
        await Wake(.62, .88, "window again");
        if (scenario == "wake-sample")
        {
            await host.ProbePlayer("window.addEventListener('pointermove',e=>e.stopPropagation(),{capture:true,once:true})");
            await Wake(.32, .28, "window with an intercepted pointer event");
            if (!host.Paused)
                InvokeButton(deck!.Play);
            await Until(() => host.Paused);
            await NativeWake("paused window");
            AssertQA(host.Paused, "waking controls preserves pause");
            await host.ProbePlayer("""
                (() => {
                    const box = document.createElement('div');
                    box.id = 'wake-prompt';
                    box.setAttribute('role','dialog');
                    box.setAttribute('aria-modal','true');
                    box.style.cssText = 'position:fixed;inset:25%;background:black';
                    document.body.appendChild(box);
                })()
                """);
            await Until(() => host.PromptVisible && screenPopup?.IsOpen == false);
            PointerChecks.SampleCursor = PointerChecks.At(this, screen!, .46, .45);
            PointerChecks.Send(this, screen!, .31, .46, 0x200);
            await Task.Delay(480);
            AssertQA(screenPointer?.IsEnabled == false && screenPopup?.IsOpen == false, "site dialogs suspend both movement paths");
            await host.ProbePlayer("document.getElementById('wake-prompt').remove()");
            await Until(() => !host.PromptVisible && screenPopup?.IsOpen == true);
            await ShowNativeSiteControls(true);
            PointerChecks.SampleCursor = PointerChecks.At(this, screen!, .65, .61);
            PointerChecks.Send(this, screen!, .39, .66, 0x200);
            await Task.Delay(420);
            AssertQA(screenPopup?.IsOpen == false, "manual station mode stays in control on motion");
            await ShowNativeSiteControls(false);
        }
        ToggleFullScreen();
        await Task.Delay(500);
        await Wake(.44, .33, "fullscreen");
        ToggleFullScreen();
        await Task.Delay(420);
        ToggleMini();
        await Task.Delay(420);
        await Wake(.35, .31, "mini");
        if (scenario == "wake-sample")
            await NativeWake("mini without web events");
        RestoreMain();
        await Task.Delay(420);
        await Wake(.34, .72, "restored window");
        EndPlayback();
        PointerChecks.SampleCursor = null;
        AssertQA(screenIdle == null && screenPointer == null && screenPopup == null && web == null, "closing releases control tracking and the popup");
        if (scenario == "wake-sample")
        {
            OpenLocal(SamplePath);
            await Until(() => shownStream && media != null && screenPopup?.IsOpen == true);
            media!.Pause();
            // On the isolated desktop, WM_MOUSEMOVE alone is not a XAML pointer.
            // Verify the same missed-input recovery without synthesizing global input.
            PointerChecks.SampleCursor = PointerChecks.At(this, screen!, .5, .45);
            await Until(() => screenPopup?.IsOpen == false, 5400);
            PointerChecks.SampleCursor = PointerChecks.At(this, screen!, .48, .43);
            await Task.Delay(420);
            AssertQA(await Inspect("paused local video"), "local video also wakes after idle");
            EndPlayback();
            PointerChecks.SampleCursor = null;
        }
    }
}
#endif
