using Microsoft.Web.WebView2.Core;
using Windows.Foundation;

namespace Bili.Desktop;

/// <summary>One native WebView2 controller. The parent HWND changes in place for picture-in-picture.</summary>
internal sealed partial class WebSurface : IDisposable
{
    const string Host = "bili-host.invalid";
    const string Document = "https://" + Host + "/index.html";
    CoreWebView2Controller? controller;
    CoreWebView2Environment? environment;
    nint parent;
    bool disposed, configured;
    enum Presentation
    {
        Loading, Ready, Visible
    }
    Presentation presentation;
    Rect last;
    public bool Visible => presentation == Presentation.Visible && controller?.IsVisible == true;
    public string? ProfileName
    {
        get; private set;
    }
    internal IEnumerable<int> ProcessIds()
    {
        if (environment == null)
            yield break;
        var entries = environment.GetProcessInfos();
        for (int i = 0; i < entries.Count; i++)
            yield return (int)entries[i].ProcessId;
    }
#if BILI_QA
    internal async Task<string> StateAsync()
    {
        try
        {
            const string state = "Array.from(document.querySelectorAll('video,bwp-video'),v=>[v.currentTime,v.videoWidth,v.videoHeight,v.paused,v.readyState])";
            return await MediaScriptAsync(state) ?? "unavailable";
        }
        catch (Exception) { return "unavailable"; }
    }
#endif
    public CoreWebView2? View => configured ? controller?.CoreWebView2 : null;
    bool lowerMemory, memoryHintUnavailable;
    public void SetInactive(bool inactive)
    {
        bool lower = inactive && Paused && SoundReady;
        if (lower == lowerMemory || memoryHintUnavailable || disposed || View is not { } view)
            return;
        try
        {
            view.MemoryUsageTargetLevel = lower ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            lowerMemory = lower;
        }
        catch (Exception ex) when (ex is NotImplementedException or InvalidCastException or System.Runtime.InteropServices.COMException)
        {
            memoryHintUnavailable = true;
        }
    }
    Target? videoTarget;
    string? lastVerifiedSource;
    public event Action? BeforeDocumentChange;
    public event Action<Target>? VideoRequested;
    bool MatchesVideo(string source)
    {
        if (!firstParty || videoTarget == null)
            return false;
        if (source == lastVerifiedSource)
            return true;
        if (!Address.VideoPage(source) || !Address.TryParse(source, false, out var target) ||
            target.Id != videoTarget.Id || target.Page != videoTarget.Page)
            return false;
        lastVerifiedSource = source;
        return true;
    }
    public event Action<string>? Status;
    public event Action<VirtualKey, bool>? Shortcut;
    public event Action? SpaceReleased;
    public event Action<string>? External;
    public event Action<bool>? Fullscreen;
    public event Action? Failed;
    static CoreWebView2ControllerWindowReference Ref(nint h) => CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)h);

#if BILI_QA
    public async Task OpenAsync(nint window, string address, string directory, CancellationToken ct)
    {
        await PrepareAsync(window, new BrowserContext(directory), ct);
        await NavigateAsync(address, ct, true, false);
    }
#endif
    // Prepare a hidden controller while video metadata is loading. No page is
    // available to the shell and no site navigation can happen at this stage.
    public async Task PrepareAsync(nint window, BrowserContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ProfileName = context.Profile;
#if BILI_QA
        MarkOpen?.Invoke("creating controller");
#endif
        var (env, c) = await context.OpenAsync(window, ct);
        if (disposed || ct.IsCancellationRequested)
        {
            c.Close();
            return;
        }
        AttachController(window, env, c);
    }

    void AttachController(nint window, CoreWebView2Environment env, CoreWebView2Controller c)
    {
        environment = env;
        controller = c;
        parent = window;
        c.IsVisible = false;
        // Explicitly associate the new child with its host, just as we do on
        // return from mini mode. Otherwise it can initially paint behind the
        // WinUI content even while the embedded player reports active playback.
        c.ParentWindow = Ref(window);
        c.DefaultBackgroundColor = Rgb("090C0F");
        c.AcceleratorKeyPressed += Accelerator;
#if BILI_QA
        MarkOpen?.Invoke("controller ready");
#endif
    }

    internal Action<string>? Timing;
    bool scriptInstalled;
    // Register the local script while details are in flight. Do not load any
    // site content until the requested item and its resume offset are known.
    internal async Task PrepareVideoScript(bool muted, bool comments)
    {
        if (disposed || controller == null || scriptInstalled) return;
        firstParty = true;
        await SetupMediaAsync(controller.CoreWebView2, "", muted, comments);
        scriptInstalled = true;
    }

    public async Task NavigateAsync(string address, CancellationToken ct, bool muted, bool comments)
    {
        ct.ThrowIfCancellationRequested();
        if (disposed || configured || controller == null || environment == null)
            throw new InvalidOperationException("播放器未就绪。");
        firstParty = Address.VideoPage(address);
        presentation = firstParty ? Presentation.Loading : Presentation.Visible;
        if (firstParty ? !Address.TryParse(address, false, out videoTarget) : !IsLiveFrame(address))
            throw new InvalidOperationException("不支持此播放器。");
        IsQuiet = muted;
        var web = controller.CoreWebView2;
        web.Settings.IsWebMessageEnabled = true;
        if (!firstParty)
            web.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "Assets", "Host"), CoreWebView2HostResourceAccessKind.Deny);
#if BILI_QA
        detachPage += SimulatePlayerStall(environment, web, address);
        void TraceLoading(WebView sender, CoreWebView2ContentLoadingEventArgs args) => MarkOpen?.Invoke("content loading");
        void TraceDom(WebView sender, CoreWebView2DOMContentLoadedEventArgs args) => MarkOpen?.Invoke("DOM ready");
        web.ContentLoading += TraceLoading;
        web.DOMContentLoaded += TraceDom;
        detachPage += () =>
        {
            web.ContentLoading -= TraceLoading;
            web.DOMContentLoaded -= TraceDom;
        };
#endif
        if (!scriptInstalled) await SetupMediaAsync(web, address, muted, comments);
        if (firstParty && Timing != null && !disposed)
        {
            void DomReady(WebView sender, CoreWebView2DOMContentLoadedEventArgs args) => Timing?.Invoke("dom");
            web.DOMContentLoaded += DomReady;
            detachPage += () => web.DOMContentLoaded -= DomReady;
        }
        if (disposed || ct.IsCancellationRequested)
            return;
        if (!firstParty)
        {
            // A desktop sound button does not produce an input gesture in a
            // nested frame. Grant playback only to our own local parent.
            try
            {
                await web.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay, "https://" + Host, CoreWebView2PermissionState.Allow);
            }
            catch (Exception error) when (error is NotImplementedException or InvalidCastException or System.Runtime.InteropServices.COMException) { }
            if (disposed || ct.IsCancellationRequested)
                return;
        }
        if (firstParty) SuppressEmbeddedDiscussion(environment, web);
        BindNavigation(web);
#if BILI_QA
        MarkOpen?.Invoke("navigation requested");
#endif
        configured = true;
        Timing?.Invoke("navigation");
        web.Navigate(firstParty ? address : Document + "#" + Uri.EscapeDataString(address));
    }

#if BILI_QA
    internal int SuppressedDiscussionReads;
#endif
    // The embedded page is used for playback only. Its automatic discussion
    // requests must never race the independent, click-to-open native panel.
    void SuppressEmbeddedDiscussion(CoreWebView2Environment env, WebView web)
    {
        const string pattern = "https://api.bilibili.com/x/v2/reply*";
        void IgnoreReply(WebView sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (e.Request.Method != "GET" || !e.Request.Uri.StartsWith("https://api.bilibili.com/x/v2/reply", StringComparison.Ordinal)) return;
            e.Response = env.CreateWebResourceResponse(null, 204, "No Content", "Cache-Control: no-store\r\n");
#if BILI_QA
            SuppressedDiscussionReads++;
#endif
        }
        web.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += IgnoreReply;
        detachPage += () =>
        {
            web.WebResourceRequested -= IgnoreReply;
            web.RemoveWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
        };
    }

    void BindNavigation(WebView web)
    {
        web.NewWindowRequested += NewWindow;
        web.NavigationStarting += Starting;
        if (firstParty)
            web.SourceChanged += SourceChanged;
        web.NavigationCompleted += Completed;
        web.ProcessFailed += ProcessFailed;
        web.WebMessageReceived += MessageReceived;
        web.ContainsFullScreenElementChanged += FullScreenChanged;
        detachPage += () =>
        {
            web.NewWindowRequested -= NewWindow;
            web.NavigationStarting -= Starting;
            if (firstParty)
                web.SourceChanged -= SourceChanged;
            web.NavigationCompleted -= Completed;
            web.ProcessFailed -= ProcessFailed;
            web.WebMessageReceived -= MessageReceived;
            web.ContainsFullScreenElementChanged -= FullScreenChanged;
        };
    }

    void NewWindow(WebView web, CoreWebView2NewWindowRequestedEventArgs a)
    {
        a.Handled = true;
        if (!disposed && a.IsUserInitiated && Uri.TryCreate(a.Uri, UriKind.Absolute, out var u) && Address.IsBili(u) && u.Scheme == "https")
            External?.Invoke(a.Uri);
    }

    void Starting(WebView web, CoreWebView2NavigationStartingEventArgs a)
    {
        if (disposed)
            return;
        if (firstParty ? MatchesVideo(a.Uri) : a.Uri.StartsWith(Document + "#", StringComparison.Ordinal))
        {
            pendingNavigation = a.NavigationId;
            return;
        }
        a.Cancel = true;
        if (firstParty && Address.VideoPage(a.Uri))
        {
            // The desktop queue owns automatic advancement. A manual
            // video navigation must start its own history and controls.
            if ((a.IsUserInitiated || a.IsRedirected && videoTarget?.Id.StartsWith("av", StringComparison.Ordinal) == true) &&
                Address.TryParse(a.Uri, false, out var target))
                VideoRequested?.Invoke(target);
            return;
        }
        if (a.IsUserInitiated && AccountStatus.IsHost(a.Uri, "www.bilibili.com"))
            External?.Invoke(a.Uri);
    }

    void SourceChanged(WebView web, CoreWebView2SourceChangedEventArgs e)
    {
        if (disposed || e.IsNewDocument || MatchesVideo(web.Source))
            return;
        // History API part changes don't create a new document. Stop
        // accepting the old clock before dispatching the next session.
        BeginDocument();
        if (Address.VideoPage(web.Source) && Address.TryParse(web.Source, false, out var target))
            VideoRequested?.Invoke(target);
        else
            PageFailed();
    }

    void Completed(WebView web, CoreWebView2NavigationCompletedEventArgs a)
    {
        if (disposed)
            return;
        if (pendingNavigation == a.NavigationId)
            pendingNavigation = null;
        if ((!a.IsSuccess || a.HttpStatusCode >= 400) && a.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            PageFailed();
    }

    void ProcessFailed(WebView web, CoreWebView2ProcessFailedEventArgs a)
    {
        if (disposed)
            return;
        pageFaulted = true;
        if (a.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            Failed?.Invoke();
    }

    void PageFailed()
    {
        pageFaulted = true;
        Failed?.Invoke();
    }

    void MessageReceived(WebView web, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (disposed)
            return;
        if (firstParty && MatchesVideo(e.Source) && MatchesVideo(web.Source))
        {
            OnMediaEvent(e);
            return;
        }
        if (firstParty || !e.Source.StartsWith(Document + "#", StringComparison.Ordinal))
            return;
        string message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch { return; }
        if (message is "frame-ready" or "ended" or "click-to-start" or "playing" or "quality-changed")
            Status?.Invoke(message);
    }

    void FullScreenChanged(WebView web, object args)
    {
        if (!disposed)
            Fullscreen?.Invoke(web.ContainsFullScreenElement);
    }

    void Accelerator(CoreWebView2Controller sender, CoreWebView2AcceleratorKeyPressedEventArgs args)
    {
        if (PromptVisible)
            return;
        if (!disposed && args.KeyEventKind == CoreWebView2KeyEventKind.KeyUp && (VirtualKey)args.VirtualKey == VirtualKey.Space && !editing)
        {
            args.Handled = true;
            SpaceReleased?.Invoke();
            return;
        }
        if (disposed || editing || args.KeyEventKind != CoreWebView2KeyEventKind.KeyDown)
            return;
        VirtualKey key = (VirtualKey)args.VirtualKey;
        if (Shell.Modified) return;
        if (key is VirtualKey.B or VirtualKey.Q or VirtualKey.T or VirtualKey.S or VirtualKey.Escape or VirtualKey.Space or VirtualKey.F11 ||
            Options.ShortcutKeys.Contains((int)key) || PlaybackKeys.IsDefault((int)key))
        {
            args.Handled = true;
            Shortcut?.Invoke(key, args.PhysicalKeyStatus.WasKeyDown != 0);
        }
    }
    public void Reparent(nint window)
    {
        var c = controller;
        if (c == null || disposed || parent == window)
            return;
        bool wasVisible = c.IsVisible;
        c.IsVisible = false;
        try
        {
            c.ParentWindow = Ref(window);
            parent = window;
            last = default;
        }
        catch { c.IsVisible = wasVisible; throw; }
    }
    public nint Owner => parent;
    static Rect OutsideWindow(Rect bounds)
    {
        bounds.X = -Math.Ceiling(bounds.Width) - 8;
        return bounds;
    }

    void BeginDocument()
    {
        if (disposed || presentation == Presentation.Loading || controller is not { } c)
            return;
        BeforeDocumentChange?.Invoke();
        presentation = Presentation.Loading;
        c.CoreWebView2.IsMuted = true;
        SoundReady = editing = PromptVisible = false;
        Reactions = 0;
        MediaRevision = 0;
        Position = Duration = Buffered = 0;
        Paused = true;
        if (c.IsVisible)
        {
            last = OutsideWindow(c.Bounds);
            c.Bounds = last;
        }
        Status?.Invoke("page-loading");
    }

    public void Arrange(nint window, Rect bounds, bool visible)
    {
        var c = controller;
        if (disposed || !configured || c == null)
            return;
        if (!visible || bounds.Width < 2 || bounds.Height < 2)
        {
            if (c.IsVisible)
                c.IsVisible = false;
            return;
        }
        if (parent != window)
        {
            var previous = c.IsVisible;
            c.IsVisible = false;
            try
            {
                c.ParentWindow = Ref(window);
                parent = window;
                last = default;
            }
            catch { c.IsVisible = previous; throw; }
        }
        // Keep Chromium rendering at the final size while WinUI displays its
        // loading panel. A hidden controller can throttle fit/paint callbacks.
        // The child HWND is clipped by the parent until the picture is ready.
        if (presentation == Presentation.Loading)
            bounds = OutsideWindow(bounds);
        if (!last.Equals(bounds))
        {
            c.Bounds = bounds;
            if (firstParty)
                c.ZoomFactor = Math.Clamp(Math.Min(bounds.Width / 720, bounds.Height / 405) / c.RasterizationScale, .3, 1);
            last = bounds;
        }
        c.NotifyParentWindowPositionChanged();
        if (!c.IsVisible)
            c.IsVisible = true;
        if (presentation == Presentation.Ready)
        {
            presentation = Presentation.Visible;
#if BILI_QA
            MarkOpen?.Invoke("video displayed");
#endif
            Timing?.Invoke("visible");
            ReleaseStartupMute();
            _ = MediaScriptAsync("window.__biliDesktop?.present()");
        }
    }
    public void Message(string text)
    {
        if (firstParty && text == "exit-fullscreen")
        {
            _ = MediaScriptAsync("if(document.fullscreenElement) document.exitFullscreen().catch(()=>{});");
            return;
        }
        if (!disposed && View?.Source.StartsWith(Document, StringComparison.Ordinal) == true)
            View.PostWebMessageAsString(text);
    }
}
