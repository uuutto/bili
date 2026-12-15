#if BILI_QA
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    internal Task<string?> ProbePlayer(string expression) => MediaScriptAsync(expression);
}

// Test only the HWNDs belonging to our own window on the isolated desktop.
// No global cursor movement, keyboard injection or interaction with other apps.
internal static partial class PointerChecks
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PointI
    {
        public int X, Y;
    }
    [DllImport("user32.dll")] static extern nint ChildWindowFromPointEx(nint parent, PointI pt, uint flags);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(PointI pt);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref PointI pt);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref PointI pt);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] static extern bool PostMessage(nint hwnd, uint msg, nint keys, nint location);
    static string Name(nint window)
    {
        if (window == 0)
            return "none";
        var name = new StringBuilder(150);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }
    public static string Send(Window window, FrameworkElement surface, double x, double y, uint message, int buttons = 0)
    {
        var root = WindowNative.GetWindowHandle(window);
        var at = surface.TransformToVisual(window.Content).TransformPoint(new Windows.Foundation.Point(surface.ActualWidth * x, surface.ActualHeight * y));
        double scale = surface.XamlRoot.RasterizationScale;
        var global = new PointI { X = (int)Math.Round(at.X * scale), Y = (int)Math.Round(at.Y * scale) };
        if (!ClientToScreen(root, ref global))
            throw new Exception("unpositioned test window");
        var path = new List<string>();
        var child = root;
        for (int i = 0; i < 12; i++)
        {
            var local = global;
            if (!ScreenToClient(child, ref local))
                break;
            var next = ChildWindowFromPointEx(child, local, 7);
            if (next == 0 || next == child)
                break;
            child = next;
            path.Add(Name(next));
        }
        var hit = WindowFromPoint(global);
        string probe = string.Join(" > ", path) + "; hit=" + (IsChild(root, hit) ? Name(hit) : "outside");
        if (message == 0)
        {
            for (nint h = GetWindow(root, 5); h != 0; h = GetWindow(h, 2))
                probe += " | " + Name(h) + (IsWindowVisible(h) ? "+" : "-");
            return probe;
        }
        var dest = IsChild(root, hit) ? hit : child;
        if (!IsChild(root, dest))
            throw new Exception("outside test rendering surface");
        var p = global;
        if (message != 0x20a)
            ScreenToClient(dest, ref p);
        if (!PostMessage(dest, message, buttons, ((p.Y & 65535) << 16) | (p.X & 65535)))
            throw new Exception("test pointer message failed");
        return probe;
    }
}

internal sealed partial class Shell
{
    async Task PointerTest(bool live)
    {
        mutedForCheck = true;
        if (live)
        {
            Navigate(PageId.Live);
            await Until(() => !fetching, 26000);
            OpenItem(List.Items.First(i => i.EmbedAllowed && i.OnAir != false));
        }
        else
            OpenItem(new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "鼠标操作测试" });
        await Until(() => web?.SoundReady == true, 26000);
        await CheckMotion("initial pointer test");
        await Task.Delay(1400);
        var host = web!;
        const string state = """
            (()=>{const v=document.querySelector('video,bwp-video');
              return [v.paused,v.muted,v.volume,v.currentTime]})()
            """;
        async Task Pointer(uint msg, int keys = 0, double x = .47, double y = .43)
        {
            var path = PointerChecks.Send(miniMode ? mini! : this, miniMode ? mini!.Surface : screen!, x, y, msg, keys);
            if (msg == 0)
                LogTest("Target " + path);
            await Task.Delay(60);
        }
        async Task Click()
        {
            await Pointer(0x200);
            await Pointer(0x201, 1);
            await Pointer(0x202);
            await Task.Delay(650);
        }
        await Pointer(0);
        LogTest("Before click " + await host.ProbePlayer(state));
        await Click();
        LogTest("After click " + await host.ProbePlayer(state));
        bool paused = await host.ProbePlayer("document.querySelector('video,bwp-video').paused") == "true";
        if (paused)
            await Click();
        await host.ProbePlayer("(()=>{const v=document.querySelector('video,bwp-video');v.volume=.40;v.muted=false})()");
        await Task.Delay(250);
        await Pointer(0x20a, 120 << 16);
        await Task.Delay(500);
        LogTest("After wheel " + await host.ProbePlayer(state));
        AssertQA(paused, "single click on video pauses playback");
        AssertQA(await host.ProbePlayer("!document.querySelector('video,bwp-video').paused") == "true", "second click resumes");
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "45", "wheel increases volume by five points");
        await Pointer(0x20a, -120 << 16);
        await Task.Delay(420);
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "40", "reverse wheel decreases volume by five points");
        await CheckMotion("after pointer controls");
        await RevealChecks(true);
        deck!.KeepOpen = true;
        var slider = Descendant<Slider>(CurrentControls, s => AutomationProperties.GetName(s) == "音量");
        AssertQA(slider is { IsEnabled: true, ActualWidth: > 48 }, "native volume slider is visible and enabled");
        if (!live)
        {
            // WebView input stays inside the QA player's own isolated view.
            async Task WebMouse(string type, double x, double y, bool pressed = false)
            {
                var args = JsonSerializer.Serialize(new
                {
                    type,
                    x,
                    y,
                    button = pressed || type == "mouseReleased" ? "left" : "none",
                    buttons = pressed ? 1 : 0,
                    clickCount = type == "mouseMoved" ? 0 : 1,
                    pointerType = "mouse"
                });
                await host.View!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", args);
                await Task.Delay(53);
            }
            await ShowNativeSiteControls(true);
            await WebMouse("mouseMoved", 300, 180);
            await Task.Delay(180);
            var webLoc = await host.ProbePlayer("""
              (()=>{const n=document.querySelector('.bpx-player-ctrl-volume')?.getBoundingClientRect();
                return n?[n.x+n.width/2,n.y+n.height/2]:[]})()
            """);
            var coords = JsonSerializer.Deserialize<double[]>(webLoc ?? "[]")!;
            AssertQA(coords.Length == 2 && coords.All(d => d > 0), "official volume control is within the player");
            await WebMouse("mouseMoved", coords[0], coords[1]);
            await Task.Delay(390);
            var box = await host.ProbePlayer("""
                    (()=>{const n=document.querySelector('.bpx-player-ctrl-volume-progress')?.getBoundingClientRect();
                        return n && n.height>18?[n.x+n.width/2,n.y+n.height*.72,n.y+n.height*.25]:[]})()
                """);
            var track = JsonSerializer.Deserialize<double[]>(box ?? "[]")!;
            AssertQA(track.Length == 3, "official player slider opens on hover");
            await WebMouse("mouseMoved", track[0], track[1]);
            await WebMouse("mousePressed", track[0], track[1], true);
            await Task.Delay(140);
            var beforeDrag = await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)");
            for (int k = 1; k <= 7; k++)
                await WebMouse("mouseMoved", track[0], track[1] + (track[2] - track[1]) * k / 7, true);
            await WebMouse("mouseReleased", track[0], track[2]);
            await Task.Delay(230);
            var afterDrag = await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)");
            LogTest("Slider drag " + beforeDrag + " to " + afterDrag + " native=" + slider!.Value);
            AssertQA(int.TryParse(beforeDrag, out var start) && int.TryParse(afterDrag, out var end) && end > start + 15 && Math.Abs(slider.Value - end) < 1,
                "dragging the official volume bar changes playback and updates the desktop slider");
            await WebMouse("mouseMoved", 300, 180);
            await ShowNativeSiteControls(false);
            await RevealChecks(true);
        }
        var thumb = Descendant<Microsoft.UI.Xaml.Controls.Primitives.Thumb>(slider!, t => t.ActualWidth > 0 && t.ActualHeight > 0);
        AssertQA(thumb != null && thumb.IsHitTestVisible && thumb.IsEnabled, "native volume thumb accepts pointer input");
        double thumbX() => thumb!.TransformToVisual(slider!).TransformPoint(default).X;
        var peer = new Microsoft.UI.Xaml.Automation.Peers.SliderAutomationPeer(slider!);
        var range = (Microsoft.UI.Xaml.Automation.Provider.IRangeValueProvider)peer;
        AssertQA(!range.IsReadOnly && range.Minimum == 0 && range.Maximum == 100, "slider exposes an adjustable range from 0 to 100");
        range.SetValue(23);
        await Task.Delay(245);
        var begin = thumbX();
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "23", "low volume slider position applied");
        for (int value = 24; value < 71; value++)
            range.SetValue(value);
        range.SetValue(71);
        await Task.Delay(400);
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "71" && thumbX() > begin + 18, "thumb moves and last slider position controls media");
        await Pointer(0x20a, -120 << 16);
        await Until(() => slider!.Value == 66, 3000);
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "66", "native slider follows the wheel");
        var toggle = Descendant<Button>(CurrentControls, b => AutomationProperties.GetName(b).StartsWith("暂停", StringComparison.Ordinal));
        AssertQA(toggle != null, "desktop exposes pause next to volume");
        deck.KeepOpen = false;
        InvokeButton(toggle!);
        await Task.Delay(380);
        AssertQA(await host.ProbePlayer("document.querySelector('video,bwp-video').paused") == "true", "desktop pause button");
        AssertQA(HandlePlayerKey(VirtualKey.Space), "space accepted");
        await CheckMotion("space resumes");
        ToggleMini();
        await Task.Delay(620);
        await Pointer(0);
        await Click();
        AssertQA(await host.ProbePlayer("document.querySelector('video,bwp-video').paused") == "true", "mini single click pauses");
        await Click();
        await CheckMotion("mini click resumes");
        await Pointer(0x20a, 120 << 16);
        await Task.Delay(400);
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "71", "mini wheel controls shared media");
        mini!.ChangePin(mini.PinOn);
        await Task.Delay(140);
        await RevealChecks(true);
        var miniSlider = Descendant<Slider>(CurrentControls, s => AutomationProperties.GetName(s) == "小窗音量");
        AssertQA(miniSlider is { IsEnabled: true, ActualWidth: > 48, Value: 71 }, "mini volume slider mirrors the same player");
        var smallPeer = new Microsoft.UI.Xaml.Automation.Peers.SliderAutomationPeer(miniSlider!);
        ((Microsoft.UI.Xaml.Automation.Provider.IRangeValueProvider)smallPeer).SetValue(44);
        await Task.Delay(380);
        AssertQA(await host.ProbePlayer("Math.round(document.querySelector('video,bwp-video').volume*100)") == "44", "mini slider controls real media");
        RestoreMain();
        await Task.Delay(450);
        AssertQA(webVolume?.Value == 44, "volume survives the return to the main window");
        await Capture(live ? "live-toolbar" : "video-toolbar");
        AppWindow.Resize(new SizeInt32((int)(570 * Scale), (int)(650 * Scale)));
        await Task.Delay(550);
        await RevealChecks(true);
        await Capture(live ? "live-narrow" : "video-narrow", CurrentControls);
        var bar = deck!;
        double Left(Button button) => button.TransformToVisual(bar.Root).TransformPoint(default).X;
        AssertQA(webVolume!.ActualWidth >= 60 && bar.Focus.ActualWidth > 0 && bar.Floating.ActualWidth > 0 &&
            Left(bar.Focus) < Left(bar.Floating) && Left(bar.Floating) < Left(bar.Full) &&
            Left(bar.Full) + bar.Full.ActualWidth <= bar.Root.ActualWidth + 1,
            "narrow toolbar fits volume and focus, mini, fullscreen in order");
    }
}
#endif
