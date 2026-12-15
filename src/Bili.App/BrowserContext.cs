using Microsoft.Web.WebView2.Core;

namespace Bili.Desktop;

/// <summary>Isolated WebView2 partition. Signed-in callers pass the name of a dedicated user profile.</summary>
internal sealed partial record BrowserContext(string Root, string? Profile = null)
{
    public bool Guest => Profile == null;
    async Task<(CoreWebView2Environment, CoreWebView2ControllerOptions)> PrepareAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CoreWebView2EnvironmentOptions { Language = "zh-CN", AreBrowserExtensionsEnabled = false };
        var env = await CoreWebView2Environment.CreateWithOptionsAsync("", Root, options);
        token.ThrowIfCancellationRequested();
        var setup = env.CreateCoreWebView2ControllerOptions();
        setup.IsInPrivateModeEnabled = Guest;
        if (Profile != null)
            setup.ProfileName = Profile;
        return (env, setup);
    }

    void Configure(WebView web)
    {
        if (web.Profile.IsInPrivateModeEnabled != Guest || Profile != null && !string.Equals(Profile, web.Profile.ProfileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("浏览器会话不一致，请重试。");
        var settings = web.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsWebMessageEnabled = false;
        web.PermissionRequested += (_, e) =>
        {
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
        };
        web.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
    }

    public async Task<WebView> AttachAsync(Microsoft.UI.Xaml.Controls.WebView2 surface, CancellationToken token)
    {
        var (env, setup) = await PrepareAsync(token);
        await surface.EnsureCoreWebView2Async(env, setup);
        token.ThrowIfCancellationRequested();
        var web = surface.CoreWebView2;
        Configure(web);
        return web;
    }

    public async Task<(CoreWebView2Environment Environment, CoreWebView2Controller Controller)> OpenAsync(nint window, CancellationToken token)
    {
        var (env, setup) = await PrepareAsync(token);
        var controller = await env.CreateCoreWebView2ControllerAsync(
            CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)window), setup);
        try
        {
            controller.IsVisible = false;
            token.ThrowIfCancellationRequested();
            Configure(controller.CoreWebView2);
            return (env, controller);
        }
        catch { controller.Close(); throw; }
    }

    public async Task<AccountStatus> CheckAsync(nint window, CancellationToken token)
    {
        if (Guest)
            return AccountStatus.Guest;
        try
        {
            var data = await ReadAccountAsync(window, AccountStatus.StatusPage, 262144, token);
            return AccountStatus.Parse(data);
        }
        catch (CatalogError) { return AccountStatus.Unknown; }
    }

    public async Task<LibraryPage> LibraryAsync(nint window, PageId page, LibraryCursor? cursor, CancellationToken token)
    {
        var data = await ReadAccountAsync(window, AccountLibrary.Url(page, cursor), AccountLibrary.MaxBytes, token);
        return await Task.Run(() => AccountLibrary.Parse(page, data, cursor), token);
    }

    public async Task<DashVideo?> DashAsync(nint window, Catalog catalog, Task<Item> details, int preferred, CancellationToken token)
    {
        // Only open a blank controller in parallel. Wait for the canonical BV,
        // part and playback rights before issuing the single signed GET.
        if (Guest) return null;
        var (env, controller) = await OpenAsync(window, token);
        try
        {
            var video = await details.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (Catalog.DashRequest(video) is not { } url) return null;
            var data = await ReadResponseAsync(env, controller, url, 1048576, token);
            return catalog.ParseDash(video, data, preferred);
        }
        finally { controller.Close(); }
    }

    static async Task<byte[]> ReadBodyAsync(CoreWebView2WebResourceResponseView response, int limit, CancellationToken token)
    {
        using var body = await response.GetContentAsync();
        if (body == null || body.Size < 2 || body.Size > (ulong)limit)
            throw new InvalidDataException();
        using var stream = body.AsStreamForRead();
        var bytes = new byte[(int)body.Size];
        await stream.ReadExactlyAsync(bytes, token);
        return bytes;
    }

    // Only the exact status, playback or library GET requested by the shell can return
    // data. Login documents, cookies and redirects never pass through here.
    async Task<byte[]> ReadAccountAsync(nint window, string url, int limit, CancellationToken token)
    {
        if (Guest || !(AccountStatus.IsHost(url, "api.bilibili.com") ||
            AccountStatus.IsHost(url, "api.live.bilibili.com") &&
                new Uri(url).AbsolutePath is "/xlive/web-ucenter/user/following" or "/xlive/web-ucenter/v1/xfetter/GetWebList"))
            throw new CatalogError("请先登录哔哩哔哩。");
        var (env, controller) = await OpenAsync(window, token);
        try { return await ReadResponseAsync(env, controller, url, limit, token); }
        finally { controller.Close(); }
    }

    static async Task<byte[]> ReadResponseAsync(CoreWebView2Environment env, CoreWebView2Controller controller,
        string url, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var web = controller.CoreWebView2;
        web.Settings.IsScriptEnabled = false;
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Error(bool blocked = false) => completion.TrySetException(new CatalogError(
            blocked ? "B 站暂时限制读取，请稍后再试。" : "未能读取账号数据，请检查网络后重试。", blocked));
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.NavigationStarting += (_, e) =>
        {
            if (e.Uri == url)
                return;
            e.Cancel = true;
            Error();
        };
        web.NavigationCompleted += (_, e) => { if (!e.IsSuccess) Error(); };
        web.WebResourceResponseReceived += async (_, e) =>
        {
            if (completion.Task.IsCompleted || token.IsCancellationRequested)
                return;
            try
            {
                if (e.Request.Uri != url || e.Request.Method != "GET")
                    return;
                if (e.Response.StatusCode != 200)
                {
                    Error(e.Response.StatusCode is 403 or 412 or 429);
                    return;
                }
                completion.TrySetResult(await ReadBodyAsync(e.Response, limit, token));
            }
            catch (Exception) { if (!token.IsCancellationRequested) Error(); }
        };
#if BILI_QA
        AttachLibraryFixture(env, web, url);
#endif
        var request = env.CreateWebResourceRequest(url, "GET", null, "Cache-Control: no-cache\r\nAccept: application/json\r\n");
        web.NavigateWithWebResourceRequest(request);
        try
        {
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        }
        catch (TimeoutException) { throw new CatalogError("连接 B 站超时，请稍后再试。"); }
    }

    public async Task ClearAsync(nint window)
    {
        if (Guest)
            throw new InvalidOperationException("未指定账号资料。");
        var (_, controller) = await OpenAsync(window, CancellationToken.None);
        try
        {
            var profile = controller.CoreWebView2.Profile;
            await profile.ClearBrowsingDataAsync();
            // Clearing all browsing data is the logout boundary. Some older
            // runtimes do not implement removal of the now-empty profile.
            try
            {
                profile.Delete();
            }
            catch (Exception ex) when (ex is NotImplementedException or System.Runtime.InteropServices.COMException or InvalidCastException) { }
        }
        finally { controller.Close(); }
    }
}
