#if BILI_QA
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    static string ResultDir => Environment.GetEnvironmentVariable("BILI_QA")!;
    static void LogTest(string message) => File.AppendAllText(Path.Combine(ResultDir, "result.log"), message + "\n");
    static void AssertQA(bool fact, string name)
    {
        if (!fact)
            throw new Exception(name);
        LogTest("PASS " + name);
    }
    async Task Until(Func<bool> match, int ms = 15000)
    {
        for (int i = 0; i < ms / 80; i++)
        {
            if (match())
                return;
            await Task.Delay(80);
        }
        throw new TimeoutException("Expected state was not reached in " + ms + " ms.");
    }
    async Task Capture(string name, FrameworkElement? element = null)
    {
        await Task.Delay(320);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element ?? root);
        var pixels = await bitmap.GetPixelsAsync();
        using var file = File.Create(Path.Combine(ResultDir, name + ".png"));
        using var stream = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
        LogTest($"{name} {bitmap.PixelWidth}x{bitmap.PixelHeight}");
    }
    async Task RunTestsAsync()
    {
        var scenario = Environment.GetEnvironmentVariable("BILI_TEST_CASE");
        try
        {
            LogTest("Testing " + scenario);
            await Until(() => !fetching, 28000);
            await Task.Delay(1500);
            LogTest($"Home {List.Items.Count} loaded, {List.Notice}, size {width} x {height}, {columns} columns");
            await Capture("home");
            await AdditionalChecks(scenario ?? "");
            var output = "passed";
            if (scenario is "restart" or "watch-resume")
            {
                var phase = Environment.GetEnvironmentVariable("BILI_RESTART_STEP") ?? "";
                if (scenario == "watch-resume") await ResumeChecks(phase);
                else await RestartAccountTest(phase);
                if (phase is "prepare" or "restore")
                    output += "-" + phase;
            }
            File.WriteAllText(Path.Combine(ResultDir, output), "ok");
        }
        catch (Exception error) { App.Log(error); }
        finally { await StopAsync(); }
    }
    async Task<bool> TestDialog()
    {
        var result = Ask("检查对话框", "关闭时应还原焦点和播放器。", "确认");
        await Task.Delay(500);
        var popups = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot);
        LogTest("Dialog popups: " + popups.Count);
        currentDialog?.Hide();
        return await result.WaitAsync(TimeSpan.FromSeconds(3));
    }
    async Task WebCapture(string name)
    {
        using var file = File.Create(Path.Combine(ResultDir, name + ".png"));
        using var stream = file.AsRandomAccessStream();
        await web!.View!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, stream);
        LogTest("Time, dimensions, paused, ready: " + await web.StateAsync());
        var bounds = (miniMode ? mini?.Surface : screen);
        var window = miniMode ? (Window?)mini : this;
        if (bounds != null && window != null)
            await CheckVideoPicture(window, bounds, name);
        LogTest($"{name}: {stream.Size} bytes at {bounds?.ActualWidth}x{bounds?.ActualHeight}");
    }
    static async Task CheckVideoPicture(Window window, FrameworkElement bounds, string label)
    {
        // Skip the rounded corners, transport bar and blank letterbox bands.
        // A legitimate dark frame can be followed by another, brighter frame.
        WindowChecks.Sample sample = default;
        for (int i = 0; i < 9; i++)
        {
            double w = bounds.ActualWidth, h = bounds.ActualHeight;
            sample = await WindowChecks.Read(window, bounds, new Windows.Foundation.Rect(w * .1, h * .2, w * .8, h * .6));
            if (sample.Spread > 36)
                break;
            await Task.Delay(350);
        }
        LogTest("Window picture " + label + " " + sample);
        AssertQA(sample.Spread > 36, "video content visible in the composited window " + label);
    }
    static T? Descendant<T>(DependencyObject target, Func<T, bool> predicate) where T : FrameworkElement
    {
        if (target is T current && predicate(current))
            return current;
        int count = VisualTreeHelper.GetChildrenCount(target);
        for (int i = 0; i < count; i++)
            if (Descendant(VisualTreeHelper.GetChild(target, i), predicate) is T match)
                return match;
        return null;
    }
    async Task SaveImageFromDialog(Item item)
    {
        var save = SaveCover(item);
        await Until(() => currentDialog != null || save.IsCompleted);
        if (currentDialog == null)
        {
            await save;
            throw new Exception("no cover dialog");
        }
        await Task.Delay(470);
        var button = Descendant<Button>(currentDialog, b => b.Name == "PrimaryButton" || b.Content as string == "保存");
        if (button == null)
            throw new Exception("Save button not found");
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
        await save.WaitAsync(TimeSpan.FromSeconds(6));
    }
    async Task LibraryChecks()
    {
        var item = List.Items.First(x => x.Cover != "" && x.AuthorId > 0);
        Later(item);
        AssertQA(db.Contains(PageId.Later, item), "added to watch later");
        Navigate(PageId.Later);
        AssertQA(List.Items.Count == 1, "one personal entry");
        await SaveImageFromDialog(item);
        await SaveImageFromDialog(item);
        var copies = Directory.GetFiles(Path.Combine(ResultDir, "Pictures"));
        AssertQA(copies.Length == 2 && copies.Any(p => p.Contains(" (2).")) && File.ReadAllBytes(copies[0]).SequenceEqual(File.ReadAllBytes(copies[1])), "saved two identical original images without overwriting");
        var original = await covers.OriginalAsync(item.Cover, lifetime.Token);
        AssertQA(File.ReadAllBytes(copies[0]).SequenceEqual(original.Bytes), "saved cover is byte-identical to original");
        LogTest("Saved cover bytes: " + original.Bytes.Length);
        Navigate(PageId.Rules);
        RefreshRules(prefs with
        {
            BlockedAuthors = [item.AuthorId]
        });
        Navigate(PageId.Home);
        AssertQA(List.Hidden.Any(h => h.Video.Key == item.Key), "UID filter applied");
        Navigate(PageId.Later);
        AssertQA(List.Items.Count == 1 && List.Hidden.Count == 0, "personal list unaffected");
        Navigate(PageId.Rules);
        RefreshRules(prefs with
        {
            Exceptions = [item.Key]
        });
        Navigate(PageId.Home);
        AssertQA(List.Hidden.All(h => h.Video.Key != item.Key), "restored title");
        Navigate(PageId.Live);
        await Until(() => !fetching);
        var live = List.Items.First();
        Follow(live, null);
        ChooseTopic(0, true);
        AssertQA(List.Followed && List.Items.Single().Id == live.Id, "local live follows");
        Follow(live, null);
        AssertQA(List.Items.Count == 0, "unfollow room");
        Navigate(PageId.Later);
        Later(item);
        AssertQA(List.Items.Count == 0, "removed from personal list");
    }
    async Task AdditionalChecks(string scenario)
    {
        await Task.CompletedTask;

        if (scenario is "fastfeed" or "append" or "budget" or "adaptive" or "precheck" or "smart" or "thumb" or "thumb-budget" or "shot")
            await SpeedChecks(scenario);
        if (scenario == "cache-library") await CacheLibraryChecks();
        if (scenario == "cover-memory") await CoverMemoryChecks();
        if (scenario == "maintenance") await MaintenanceChecks();
        if (scenario == "layout-custom") await CustomLayoutChecks();
        if (scenario == "favorites") await FavoritesChecks();
        if (scenario == "chapter") await ChapterChecks();
        if (scenario == "later-auto") await LaterAutoChecks();
        if (scenario == "watch-list") await LaterRailChecks();
        if (scenario == "mini-size") await MiniSizeChecks();
        if (scenario == "filters")
            await FilterChecks();
        if (scenario is "autonext" or "hotkeys")
            await VersionChecks(scenario);
        if (scenario is "actions" or "action-site" or "barlayout")
            await ActionChecks(scenario);
        if (scenario == "positions")
            await PositionChecks();
        if (scenario == "replay")
            await ReplayChecks();
        if (scenario == "guard")
            await PromptGuardChecks();
        if (scenario == "replace")
            await ReplacementChecks();
        if (scenario == "reopen")
            await ReopenChecks();
        if (scenario == "during-dialog")
            await DialogEndChecks();
        if (scenario == "focus-loss")
            await FocusLossChecks();
        if (scenario == "modes")
            await ModeChecks();
        if (scenario == "quality-memory")
            await QualityMemoryChecks();
        if (scenario == "live-mode")
            await LiveModeChecks();
        if (scenario is "wake-sample" or "wake-video" or "wake-live")
            await WakeChecks(scenario);
        if (scenario == "warm")
            await WarmChecks();
        if (scenario == "bar")
            await BarChecks();
        if (scenario == "gestures")
            await GestureChecks();
        if (scenario == "continuity")
            await ContinuityChecks();
        if (scenario == "queue")
            await QueueChecks();
        if (scenario == "state-bridge")
            await BridgeChecks();
        if (scenario is "discussion" or "discussion-online")
            await CheckDiscussion(scenario == "discussion-online");
        if (scenario == "native-social")
            await CheckNativeSocial();
        if (scenario is "native-hd" or "native-online" or "native-handoff" or "web-online" or "native-fallback")
            await CheckOnlineEngine(scenario);
        if (scenario == "opening-sample")
            await StartupSamples();
        if (scenario is "startup" or "startup-warm" or "cold-open" or "warm-open" or "press-open")
            await StartupChecks(scenario);
        if (scenario is "timeline" or "full-video" or "full-live" or "full-local" or "full-sample" or "timeline-sample")
            await PlayerChecks(scenario);
        if (scenario is "firstpaint" or "firstpaint-sample")
            await FirstPaintChecks();
        if (scenario is "pointer" or "mouse-live")
            await PointerTest(scenario == "mouse-live");
        if (scenario == "sections")
            await SectionChecks();
        if (scenario == "social")
            await SocialChecks();
        if (scenario == "stall")
            await StalledPlayerCheck();
        if (scenario == "channels")
            await ChannelChecks();
        if (scenario is "station" or "sound")
            await StationChecks(scenario);
        if (scenario == "cloud")
            await CloudChecks();
        if (scenario == "passport")
            await PassportTest();
        if (scenario == "loginclose")
            await CheckLoginShutdown();
        if (scenario == "account")
            await AccountIntegrationTest();
        if (scenario == "library")
            await LibraryChecks();
        if (scenario is "bench" or "bench-eco")
            await Benchmark();
        if (scenario is "stability" or "endurance")
            await TestStability(scenario == "endurance");
        if (scenario == "lists")
            await TestLists();
        if (scenario == "playback")
            await LongerPlayback();
        if (scenario == "matrix")
        {
            var original = List.Items;
            int combos = 0;
            foreach (var palette in Choices)
                foreach (var brightness in new[] { Brightness.Light, Brightness.Dark })
                    foreach (var state in new[] { SidebarMode.Wide, SidebarMode.Compact, SidebarMode.Hidden })
                    {
                        SetPreference(prefs with
                        {
                            Palette = palette.Id,
                            Brightness = brightness,
                            Sidebar = state
                        }, true);
                        await Task.Delay(40);
                        root.UpdateLayout();
                        if (Dark != (brightness == Brightness.Dark) || currentSidebar != state || Accent.Color != Rgb(Dark ? palette.Night : palette.Light)
                            || !ReferenceEquals(original, List.Items) || search.ActualWidth < 90)
                            throw new Exception("Appearance matrix mismatch");
                        combos++;
                    }
            AssertQA(combos == 48, "48 palettes / light-dark / navigation combinations");
            SetPreference(prefs with
            {
                Palette = "sakura",
                Brightness = Brightness.Light,
                Sidebar = SidebarMode.Auto
            }, true);
            await Capture("pink");
            var nc = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            AssertQA(nc.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough).Length >= 4, "search and titlebar buttons receive input");
            AppearanceMenu(this.palette);
            await Task.Delay(450);
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot) is { Count: > 0 } popups)
            {
                LogTest("Appearance panel visible");
                for (int i = 0; i < popups.Count; i++)
                    popups[i].IsOpen = false;
            }
            else
                throw new Exception("Palette not opened");
            await Task.Delay(320);
            Navigate(PageId.Settings);
            await Capture("prefs");
            var before = prefs;
            AppWindow.Resize(new SizeInt32(620, 610));
            await Task.Delay(340);
            await Capture("tiny-settings");
            AssertQA(currentSidebar == SidebarMode.Hidden, "automatic narrow sidebar");
            ToggleSide();
            await Task.Delay(260);
            AssertQA(currentSidebar != SidebarMode.Hidden, "hidden nav accessible");
            ToggleSide();
            AssertQA(currentSidebar == SidebarMode.Hidden, "narrow sidebar can be collapsed again");
            ToggleSide();
            Navigate(PageId.Rules);
            await Capture("tiny-rules");
            Navigate(PageId.Cache);
            await Capture("tiny-cache");
            SetPreference(before, true);
            Navigate(PageId.Home);
            List.Items = Enumerable.Range(0, 1000).Select(n => new Item { Id = "entry" + n, Title = "Virtualization check " + n, Kind = MediaKind.Video }).ToList();
            ApplyFeed(false);
            await Task.Delay(340);
            feedScroll!.ChangeView(null, 50000, null, true);
            await Task.Delay(500);
            int active = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(cards);
            LogTest($"Realized {active} of 1000");
            AssertQA(active > 0 && active < 95 && feedScroll.VerticalOffset > 2000, "virtualized feed");
            bool quote = await TestDialog();
            AssertQA(!quote && !modal, "native dialog closed without action");
        }
        if (scenario is "integrated" or "live" or "vod")
        {
            mutedForCheck = true;
            foreach (string name in scenario == "integrated" ? new[] { "vod", "live" } : new[] { scenario })
            {
                bool live = name == "live";
                if (live)
                {
                    Navigate(PageId.Live);
                    await Until(() => !fetching);
                    AssertQA(List.Items.Count > 0, "live directory available");
                    await Capture("live-directory");
                }
                var video = List.Items.FirstOrDefault(x => x.EmbedAllowed) ?? throw new Exception("no available media");
                LogTest("Opening " + name);
                OpenItem(video);
                await Until(() => shownStream || playerWork == null, 36000);
                if (!shownStream)
                    LogTest("Load issue: " + playerNotice);
                AssertQA(shownStream && web?.Visible == true, "render host ready " + name);
                var current = web!;
                int seq = generation;
                await Task.Delay(3600);
                await Capture(name + "-layout");
                await WebCapture(name + "-main");
                if (live)
                {
                    AssertQA(current.SoundReady && current.IsQuiet, "live player starts muted");
                    AssertQA(await current.ToggleSoundAsync(), "live mute button toggles the active document");
                    await Until(() => !current.IsQuiet);
                    AssertQA(current.View!.IsMuted && !current.IsQuiet, "live audio restores under silent test guard");
                    await Task.Delay(450);
                    LogTest("post unmute " + await current.StateAsync());
                    await CheckMotion("while unmuted live");
                    HandlePlayerKey(VirtualKey.M);
                    await Until(() => current.IsQuiet);
                    AssertQA(current.IsQuiet, "live shortcut mutes the same player");
                    for (int i = 0; i < 20; i++)
                    {
                        ToggleMinimal();
                        await Task.Delay(75);
                        ToggleMinimal();
                        await Task.Delay(75);
                    }
                    AssertQA(!minimal && generation == seq && web == current, "20 live mode round-trips keep same controller");
                    ToggleMinimal();
                    await Task.Delay(440);
                    await Capture("minimal-layout");
                    await WebCapture("minimal-picture");
                }
                ToggleMini();
                await Task.Delay(750);
                AssertQA(miniMode && mini != null && mini.IsTopmost && mini.Independent, "independent pinned " + name);
                AssertQA(web == current && seq == generation && current.Owner == mini!.Hwnd && current.Visible, "same controller reparented " + name);
                await Capture(name + "-under");
                await Capture(name + "-mini-layout", mini!.Surface.Parent as FrameworkElement);
                await WebCapture(name + "-mini");
                SetPinned(false);
                AssertQA(!mini.IsTopmost, "unpin " + name);
                SetPinned(true);
                AssertQA(mini.IsTopmost, "pin " + name);
                mini.CycleSize();
                await Task.Delay(360);
                LogTest("width: " + mini.AppWindow.Size.Width);
                var presenter = (OverlappedPresenter)AppWindow.Presenter;
                presenter.Minimize();
                await Task.Delay(1100);
                AssertQA(presenter.State == OverlappedPresenterState.Minimized && mini.AppWindow.IsVisible && current.Visible, "primary can minimize without hiding mini " + name);
                await Task.Delay(1750);
                await WebCapture(name + "-minimized");
                AssertQA(AbovePeer(mini.Hwnd), "higher in window order than separate normal app " + name);
                await CheckMotion(name);
                await WebCapture(name + "-continued");
                RestoreMain();
                await Task.Delay(850);
                AssertQA(!miniMode && mini == null && seq == generation && current.Owner == Handle && web == current && current.Visible, "restored to main " + name);
                if (live)
                    AssertQA(minimal, "live minimal layout recovered");
                await WebCapture(name + "-restored");
                if (live)
                    Back();
                ToggleMini();
                await Task.Delay(300);
                EndPlayback();
                await Task.Delay(400);
                AssertQA(!miniMode && now == null && mini == null && web == null && current.View == null, "no leftover player after closing " + name);
            }
        }
        if (scenario == "local")
        {
            mutedForCheck = true;
            Navigate(PageId.Cache);
            await Capture("cache-empty");
            var sample = Item.Local(SamplePath, "晨湖 · 无声短片");
            cache.Add(sample, SamplePath, true);
            await Until(() => cache.Find(sample) != null);
            await Capture("cache-full");
            OpenItem(sample);
            await Until(() => shownStream || playerWork == null);
            LogTest("Native: " + playerNotice);
            AssertQA(shownStream && playingFromCache && media != null, "native offline media opened");
            await Until(() => media!.PlaybackSession.Position.TotalSeconds > .4);
            await Capture("local");
            var native = media!;
            AssertQA(transport != null && transport.Layer.Parent == screen, "local transport attached");
            transport!.Mute();
            AssertQA(!native.IsMuted, "unmute local");
            native.Volume = .62;
            transport.Mute();
            AssertQA(native.IsMuted && Math.Abs(native.Volume - .62) < .01, "local mute leaves the selected level intact");
            native.Volume = 0;
            HandlePlayerKey(VirtualKey.M);
            AssertQA(!native.IsMuted && Math.Abs(native.Volume - .62) < .01, "local unmute restores the last nonzero level");
            transport.AdjustVolume(120);
            AssertQA(!native.IsMuted && Math.Abs(native.Volume - .67) < .01, "local wheel increases volume by five points");
            transport.AdjustVolume(-120);
            AssertQA(Math.Abs(native.Volume - .62) < .01, "local reverse wheel decreases volume");
            transport.Mute();
            transport.SetSpeed(1.5);
            await Task.Delay(260);
            AssertQA(Math.Abs(native.PlaybackSession.PlaybackRate - 1.5) < .01, "local speed selection");
            transport.SetSpeed(1);
            transport.Toggle();
            await Task.Delay(260);
            AssertQA(native.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused, "local controls pause");
            transport.Seek(4);
            await Task.Delay(350);
            AssertQA(Math.Abs(native.PlaybackSession.Position.TotalSeconds - 4) < .6, "seek local");
            transport.Toggle();
            await Task.Delay(640);
            AssertQA(native.PlaybackSession.Position.TotalSeconds > 4.1, "resume local");
            native.Pause();
            native.PlaybackSession.Position = TimeSpan.FromSeconds(8);
            await Task.Delay(300);
            ToggleMini();
            await Task.Delay(520);
            AssertQA(miniMode && mini!.IsTopmost && mini.Independent, "native independent mini");
            AssertQA(transport.Layer.Parent == mini!.Surface && AbovePeer(mini.Hwnd), "local controls in front of separate peer");
            await Capture("mini", mini!.Surface.Parent as FrameworkElement);
            ToggleMini();
            await Task.Delay(600);
            AssertQA(!miniMode && native == media && Math.Abs(native.PlaybackSession.Position.TotalSeconds - 8) < .6, "native paused position kept");
            EndPlayback();
            AssertQA(now == null && media == null && transport == null, "local released");
        }
        if (scenario == "web")
        {
            foreach (var kind in new[] { "video", "live" })
            {
                Item item;
                if (kind == "video")
                    item = List.Items.FirstOrDefault() ?? new Item { Kind = MediaKind.Video, Id = "BV1xx411c7mD", Title = "test" };
                else
                    item = (await catalog.RoomsAsync(Catalog.LiveTopics[0], "", 1, default)).Items.First();
                using var test = new WebSurface();
                test.Status += text => LogTest("Event: " + text);
                test.Failed += () => LogTest("Failed");
                LogTest("Creating " + kind);
                var link = item.IsLive ? Address.Embed(item, true, false) : Address.Watch(item);
                await test.OpenAsync(Handle, link, Path.Combine(db.Root, "WebTest"), lifetime.Token);
                test.Arrange(Handle, new Windows.Foundation.Rect(150, 150, 800, 450), true);
                LogTest("Waiting for " + kind);
                await Task.Delay(7000);
                AssertQA(test.View != null && (item.IsLive ? test.View.Source.StartsWith("https://bili-host.invalid/") : Address.VideoPage(test.View.Source)), "intended origin for " + kind);
                using var file = File.Create(Path.Combine(ResultDir, "embedded-" + kind + ".png"));
                using var image = file.AsRandomAccessStream();
                await test.View!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, image);
                LogTest("Snapshot " + image.Size);
                await Task.Delay(350);
            }
        }
        if (scenario == "pages")
        {
            Navigate(PageId.Settings);
            await Capture("settings");
            RefreshRules(prefs with
            {
                Words = ["游戏", "挑战"]
            });
            route = PageId.Rules;
            Navigate(PageId.Rules);
            await Capture("rules");
            Navigate(PageId.Live);
            await Until(() => !fetching, 25000);
            await Task.Delay(1100);
            await Capture("rooms");
            Navigate(PageId.History);
            await Capture("history");
        }
        if (scenario == "smoke")
        {
            ToggleSide();
            SetPreference(prefs with
            {
                Brightness = Brightness.Dark,
                Palette = "iris"
            }, true);
            await Capture("dark");
            AppWindow.Resize(new SizeInt32(760, 620));
            await Capture("small");
        }
    }
}
#endif
