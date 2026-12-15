using Microsoft.Web.WebView2.Core;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    CoreWebView2Frame? liveFrame;
    bool firstParty, editing;
    public bool PromptVisible
    {
        get; private set;
    }
    public int MediaRevision
    {
        get; private set;
    }
    public Preferences Options { get; set; } = new();
    public async Task<bool> SetSpeedAsync(double rate, bool temporary = false)
    {
        if (!firstParty || !PlaybackPolicy.ValidSpeed(rate))
            return false;
        var number = rate.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await MediaScriptAsync($"window.__biliDesktop?.speed({number},{(temporary ? "true" : "false")})") == "true";
    }
    public async Task<bool> SetCommentsAsync(bool enabled)
    {
        if (!firstParty)
        {
            Message(enabled ? "danmaku-on" : "danmaku-off");
            return true;
        }
        return await MediaScriptAsync(enabled ? "window.__biliDesktop?.danmaku(true)" : "window.__biliDesktop?.danmaku(false)") == "true";
    }
    public Task SetBarAsync(bool enabled) => MediaScriptAsync(
        enabled ? "window.__biliDesktop?.bar(true)" : "window.__biliDesktop?.bar(false)");
    public bool IsQuiet
    {
        get; private set;
    }
    public bool SoundReady
    {
        get; private set;
    }
    public event Action? SoundChanged;
    static bool IsLiveFrame(string url) => AccountStatus.IsHost(url, "www.bilibili.com")
        && new Uri(url).AbsolutePath == "/blackboard/live/live-activity-player.html";

    // Read the bundled script once, in parallel with controller and metadata
    // preparation. The per-session settings are still built on each open.
    static Task<string>? controlsTemplate;
    internal static Task<string> ReadControls() =>
        controlsTemplate is { IsFaulted: false } task ? task :
            controlsTemplate = File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Player", "controls.js"));

    async Task SetupMediaAsync(WebView web, string address, bool muted, bool comments)
    {
        // Silence a new rendering surface until the requested startup state has
        // reached the media element. The test build never outputs any sound.
#if BILI_QA
        web.IsMuted = true;
#else
        web.IsMuted = firstParty || muted;
#endif
        var template = await ReadControls();
        if (disposed) return;
        var script = template
            .Replace("__LIVE__", !firstParty ? "true" : "false")
            .Replace("__MUTED__", muted ? "true" : "false")
            .Replace("__COMMENTS__", comments ? "true" : "false")
            .Replace("__OPTIONS__", System.Text.Json.JsonSerializer.Serialize(new
            {
                speed = Options.Speed,
                volume = Options.Volume,
                hold = Options.MouseHold,
                edges = Options.EdgeSeek
            }));
#if BILI_QA
        if (firstParty && Environment.GetEnvironmentVariable("BILI_TEST_CASE") is "cold-open" or "warm-open" or "press-open")
            script = StartupProbe + "\n" + script;
#endif
        if (firstParty)
        {
            // A reload reuses the controller but starts a new document.
            // Cover the outgoing picture before the next HTML can paint.
            void CoverDocument(WebView sender, CoreWebView2ContentLoadingEventArgs args) => BeginDocument();
            web.ContentLoading += CoverDocument;
            detachPage += () => web.ContentLoading -= CoverDocument;
            // Register once on this controller. The script also checks the
            // exact official origin and video path and is idempotent on reload.
            try
            {
                string id = await web.AddScriptToExecuteOnDocumentCreatedAsync("if (window === window.top) {\n" + script + "\n}");
                if (!disposed)
                    detachPage += () => web.RemoveScriptToExecuteOnDocumentCreated(id);
                return;
            }
            catch (Exception ex) when (ex is NotImplementedException or System.Runtime.InteropServices.COMException) { }
            if (disposed)
                return;
            async void Install(WebView sender, CoreWebView2DOMContentLoadedEventArgs args)
            {
                if (disposed || !MatchesVideo(web.Source))
                    return;
                await MediaScriptAsync(script);
            }
            web.DOMContentLoaded += Install;
            detachPage += () => web.DOMContentLoaded -= Install;
            return;
        }
        string frameAddress = address.Replace("&danmaku=0&", "&danmaku=1&", StringComparison.Ordinal);
        web.FrameCreated += (_, args) =>
        {
            var frame = args.Frame;
            bool verified = false;
            frame.NavigationStarting += (_, e) =>
            {
                verified = IsLiveFrame(e.Uri) && e.Uri == frameAddress;
                if (!verified && frame == liveFrame)
                    liveFrame = null;
            };
            frame.Destroyed += (_, _) => { if (liveFrame == frame) liveFrame = null; };
            frame.WebMessageReceived += (_, e) =>
            {
                if (!disposed && verified && frame == liveFrame && IsLiveFrame(e.Source))
                    OnMediaEvent(e);
            };
            frame.DOMContentLoaded += async (_, _) =>
            {
                if (!verified || disposed)
                    return;
                liveFrame = frame;
                await MediaScriptAsync(script);
            };
        };
    }

    void ReleaseStartupMute()
    {
#if !BILI_QA
        // The media element owns volume after the picture is presented.
        if (presentation == Presentation.Visible && SoundReady && View?.IsMuted == true)
            View.IsMuted = false;
#endif
    }

    void OnMediaEvent(CoreWebView2WebMessageReceivedEventArgs e)
    {
        string message;
        try
        {
            message = e.TryGetWebMessageAsString();
        }
        catch { return; }
        if (firstParty && message.Length is >= 7 and <= 12 && message.StartsWith("media:", StringComparison.Ordinal) &&
            int.TryParse(message.AsSpan(6), out int revision) && revision == MediaRevision + 1)
        {
            if (MediaRevision > 0)
            {
                BeforeDocumentChange?.Invoke();
                Position = Duration = Buffered = 0;
                MediaRevision = revision;
                Status?.Invoke("media-replaced");
            }
            else
                MediaRevision = revision;
            return;
        }
        if (message.StartsWith("timeline:", StringComparison.Ordinal))
        {
            ReceiveClock(message);
            return;
        }
        if (message.Length is >= 7 and <= 9 && message.StartsWith("level:", StringComparison.Ordinal)
            && int.TryParse(message.AsSpan(6), out int level) && level is >= 0 and <= 100)
        {
            Level = level;
            if (level > 0)
                LastAudibleLevel = level;
            SoundChanged?.Invoke();
            return;
        }
        if (firstParty && message.Length == 11 && message.StartsWith("reactions:", StringComparison.Ordinal)
            && message[10] is >= '0' and <= '7')
        {
            Reactions = message[10] - '0';
            Status?.Invoke("reactions");
            return;
        }
        switch (message)
        {
            case "first-frame" when firstParty:
                Timing?.Invoke("frame");
                break;
            case "paused":
            case "resumed":
                Paused = message == "paused";
                SoundChanged?.Invoke();
                break;
            case "prompt-open":
            case "prompt-closed":
                PromptVisible = message == "prompt-open";
                Status?.Invoke(message);
                break;
            case "editing":
            case "viewing":
                editing = message == "editing";
                if (editing)
                    Status?.Invoke("editing");
                break;
            case "sound-on":
            case "sound-off":
                IsQuiet = message == "sound-off";
                SoundReady = true;
                ReleaseStartupMute();
                SoundChanged?.Invoke();
                break;
            case "media-ready":
#if BILI_QA
                MarkOpen?.Invoke("video fits");
#endif
                if (presentation == Presentation.Loading)
                    presentation = Presentation.Ready;
                Status?.Invoke(message);
                break;
            case "watching" when Visible && firstParty:
                Timing?.Invoke("motion");
                Status?.Invoke(message);
                break;
            case "part-ended" when presentation == Presentation.Visible && firstParty:
            case "hold-start" when firstParty && Visible && !PromptVisible:
            case "hold-end" when firstParty:
            case "show-timeline" when Visible:
            case "toggle-fullscreen" when Visible:
            case "quality-changed":
            case "buffering" when Visible && !PromptVisible:
            case "buffered" when Visible:
            case "click-to-start":
            case "site-prompt":
            case "playing" when !firstParty:
                Status?.Invoke(message);
                break;
        }
    }
    async Task<string?> MediaScriptAsync(string script)
    {
        pendingScripts++;
        try
        {
            if (disposed || View is not WebView view)
                return null;
            string result;
            if (firstParty && MatchesVideo(view.Source))
                result = await view.ExecuteScriptAsync(script);
            else if (liveFrame != null && view.Source.StartsWith(Document + "#", StringComparison.Ordinal))
                result = await liveFrame.ExecuteScriptAsync(script);
            else
                return null;
            return disposed ? null : result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException or OperationCanceledException) { return null; }
        finally { pendingScripts--; }
    }
    public async Task<bool> ToggleSoundAsync() =>
        await MediaScriptAsync("window.__biliDesktop?.toggle()") == "true";
}
