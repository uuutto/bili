using Microsoft.Web.WebView2.Core;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    Action? detachPage;
    ulong? pendingNavigation;
    int pendingScripts;
    bool pageFaulted;

    // A controller may cross a playback boundary, but its WebSurface and all
    // callbacks, script registrations and playback state belong to one item.
    public bool TryAttachPrepared(nint window, BrowserContext context, CoreWebView2Environment env, CoreWebView2Controller c)
    {
        bool attached = false;
        try
        {
            if (disposed || configured || controller != null || window == 0)
                return false;
#if BILI_QA
            MarkOpen?.Invoke("creating controller");
#endif
            var web = c.CoreWebView2;
            var profile = web.Profile;
            if (c.IsVisible || web.Source is not (null or "" or "about:blank") || web.Settings.IsWebMessageEnabled ||
                profile.IsInPrivateModeEnabled != context.Guest ||
                context.Profile != null && !string.Equals(profile.ProfileName, context.Profile, StringComparison.OrdinalIgnoreCase))
                return false;
            var expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.Root));
            bool MatchesFolder(string path) => !string.IsNullOrEmpty(path) &&
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), expected, StringComparison.OrdinalIgnoreCase);
            if (!MatchesFolder(env.UserDataFolder) || !MatchesFolder(web.Environment.UserDataFolder))
                return false;

            ProfileName = context.Profile;
            AttachController(window, env, c);
            attached = true;
            return true;
        }
        catch (Exception)
        {
            // An expired or unsupported runtime must leave this fresh surface
            // available for a normal, uncached PrepareAsync.
            if (controller == c)
            {
                controller = null;
                environment = null;
                parent = 0;
            }
            return false;
        }
        finally
        {
            if (!attached)
                CloseController(c);
        }
    }

    public void Dispose() => TakeForReuse(0);

    // Consumes this surface even on failure. The caller must immediately guard
    // navigation, replace the old document with about:blank and await completion
    // before handing the hidden controller to another surface.
    public (CoreWebView2Environment Environment, CoreWebView2Controller Controller)? TakeForReuse(nint parkingWindow)
    {
        if (disposed)
            return null;
        var c = controller;
        var env = environment;
        var detach = detachPage;
        bool eligible = parkingWindow != 0 && firstParty && configured && presentation == Presentation.Visible &&
            SoundReady && MediaRevision > 0 && !editing && !PromptVisible && !pageFaulted &&
            pendingNavigation == null && pendingScripts == 0;

        // Invalidate before touching COM. A synchronous notification or delayed
        // continuation must no longer be able to reach the shell or the child.
        disposed = true;
        configured = false;
        controller = null;
        environment = null;
        liveFrame = null;
        detachPage = null;
        BeforeDocumentChange = ClockChanged = SoundChanged = SpaceReleased = Failed = null;
        VideoRequested = null;
        Shortcut = null;
        Timing = null;
        Status = External = null;
        Fullscreen = null;
#if BILI_QA
        MarkOpen = null;
#endif
        if (c == null)
            return null;

        bool transferred = false;
        try
        {
            c.AcceleratorKeyPressed -= Accelerator;
            if (!eligible || env == null || !c.IsVisible)
                return null;
            var web = c.CoreWebView2;
            if (web.ContainsFullScreenElement || !MatchesVideo(web.Source))
                return null;

            web.IsMuted = true;
            c.IsVisible = false;
            web.Settings.IsWebMessageEnabled = false;
            web.Stop();
            detach?.Invoke();
            if (lowerMemory)
                web.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            if (parent != parkingWindow)
                c.ParentWindow = Ref(parkingWindow);
            transferred = true;
            return (env, c);
        }
        catch (Exception)
        {
            // Never pool a partially detached or failed controller.
            return null;
        }
        finally
        {
            if (!transferred)
                CloseController(c);
        }
    }

    static void CloseController(CoreWebView2Controller c)
    {
        try { c.Close(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }
}
