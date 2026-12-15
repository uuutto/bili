namespace Bili.Desktop;

internal sealed partial class Shell
{
    LibraryWindow? libraryWindow;
    void OpenAccountPage()
    {
        if (!HasProfile || !LibraryRoute || closing)
            return;
        if (route == PageId.Live && viewer != null)
            OpenSite(PageId.Live, $"https://space.bilibili.com/{viewer.Id}/relation/follow", "账号关注");
        else
            OpenSite(route, AccountLibrary.PageUrl(route), RouteName);
    }

    void OpenPost(string id)
    {
        if (HasProfile && Address.PostId(id))
            OpenSite(PageId.Dynamics, "https://t.bilibili.com/" + id, "查看动态");
    }

    void OpenSectionPage()
    {
        if (route is PageId.Popular or PageId.Ranking)
            OpenSite(route, AccountLibrary.PageUrl(route), route == PageId.Popular ? "每周必看" : "分区榜");
    }

    void ManageFollow(Item item)
    {
        if (!HasProfile)
        {
            AccountClick(accountButton);
            return;
        }
        if (item.AuthorId > 0)
            OpenSite(PageId.Live, $"https://space.bilibili.com/{item.AuthorId}", "管理关注", true);
        else if (item.PublicUrl is { } url && item.IsLive)
            OpenSite(PageId.Live, url, "管理关注", true);
    }

    void OpenSite(PageId page, string address, string title, bool follow = false)
    {
        if (closing || endingSession)
            return;
        if (libraryWindow?.AddressUrl == address)
        {
            libraryWindow.Activate();
            return;
        }
        libraryWindow?.Close();
        var context = PlaybackContext();
        var profile = context.Profile;
        var window = new LibraryWindow(AppWindow.Id, context, page, address, title, follow);
        libraryWindow = window;
        bool play = false;
        window.Play += target =>
        {
            if (closing || (HasProfile ? account?.Profile : null) != profile || libraryWindow != window)
                return;
            play = true;
            window.Close();
            Activate();
            OpenTarget(target);
        };
        window.Closed += (_, _) =>
        {
            if (libraryWindow != window)
                return;
            libraryWindow = null;
            if (pages.TryGetValue(page, out var state)) state.FreshUntil = 0;
            if (page == PageId.Live && profile != null && account?.Profile == profile && !closing)
            {
                confirmedRooms.Clear();
                if (route == PageId.Live && !List.Followed && !OnWatch)
                    ApplyFeed(true);
            }
            if (play || closing || !AccountMode || account?.Profile != profile || route != page || OnWatch)
                return;
            if (page == PageId.Live || page is PageId.Later or PageId.History)
                LoadLibrary(false);
        };
        window.Show();
    }
}

// Full official management page shares the login profile. It owns all
// destructive actions, prompts and non-video records. There is no script bridge.
internal sealed class LibraryWindow : Window
{
    readonly Microsoft.UI.Xaml.Controls.WebView2 browser = new() { DefaultBackgroundColor = Colors.White };
    readonly CancellationTokenSource work = new();
    readonly BrowserContext context;
    readonly TextBlock status = Text("正在打开站内列表…", 13, Subtle);
    readonly Button refresh;
    WebView? view;
    public PageId Page
    {
        get;
    }
    public event Action<Target>? Play;
    public string AddressUrl
    {
        get;
    }
    public LibraryWindow(WindowId main, BrowserContext context, PageId page, string address, string title, bool follow)
    {
        this.context = context;
        Page = page;
        AddressUrl = address;
        Title = title + " · bili";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "bili.ico"));
        var area = DisplayArea.GetFromWindowId(main, DisplayAreaFallback.Primary).WorkArea;
        var scale = Shell.GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;
        int width = Math.Min((int)(area.Width * .94), (int)(1160 * scale));
        int height = Math.Min((int)(area.Height * .94), (int)(790 * scale));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        var layout = Matrix("*", "a a *");
        layout.RequestedTheme = Mode;
        layout.Background = Paper;
        refresh = Btn("RefreshCw", "刷新", () => _ = ShowList(), Subtle);
        var header = Split(Stack(10, true, MarkLogo(24), Text(title, 16, Body, true), status),
            Stack(6, true, refresh, Primary("Check", "完成", Close)));
        header.Margin = Inset(16, 9);
        layout.Add(header);
        if (follow)
        {
            var hint = Text("在下方主页点「关注」或「已关注」，再点「完成」。回到「我的关注」后查看最新列表。", 13, Subtle, false, 2);
            hint.Margin = new Thickness(16, 0, 16, 9);
            layout.Add(hint, 0, 1);
        }
        layout.Add(browser, 0, 2);
        Content = layout;
        Closed += (_, _) =>
        {
            work.Cancel();
            view = null;
            browser.Close();
            work.Dispose();
        };
    }
    public void Show()
    {
        Activate();
        _ = ShowList();
    }
    bool InLibrary(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !Address.IsBili(uri) || uri.Scheme != "https")
            return false;
        string path = uri.AbsolutePath.TrimEnd('/');
        bool main = uri.IdnHost == "www.bilibili.com";
        return Page switch
        {
            PageId.History => main && path is "/history" or "/account/history",
            PageId.Later => main && path is "/watchlater" or "/watchlater/list",
            PageId.Popular or PageId.Ranking => main && path.StartsWith("/v/popular/", StringComparison.Ordinal),
            PageId.Dynamics => uri.IdnHost == "t.bilibili.com" && (path == "" || Address.PostId(path.TrimStart('/'))) ||
                main && path.StartsWith("/opus/", StringComparison.Ordinal) && Address.PostId(path[6..]),
            PageId.Live => uri.IdnHost == "space.bilibili.com" && Address.PostId(path.Split('/').ElementAtOrDefault(1) ?? "") ||
                uri.IdnHost == "live.bilibili.com" && path == new Uri(AddressUrl).AbsolutePath.TrimEnd('/'),
            _ => false
        };
    }
    void HandleLink(string url, bool user)
    {
        if (!user || view == null)
            return;
        if (Address.TryParse(url, false, out var target))
            DispatcherQueue.TryEnqueue(() => { if (view != null) Play?.Invoke(target); });
        else if (InLibrary(url)) view.Navigate(url);
        else
            status.Text = "此窗口仅支持当前页面和站内视频";
    }
    async Task ShowList()
    {
        refresh.IsEnabled = false;
        try
        {
            if (view == null)
            {
                var web = await context.AttachAsync(browser, work.Token);
                if (work.IsCancellationRequested)
                    return;
                view = web;
                web.IsMuted = true;
                web.NewWindowRequested += (_, e) => { e.Handled = true; HandleLink(e.Uri, e.IsUserInitiated); };
                web.NavigationStarting += (_, e) =>
                {
                    if (InLibrary(e.Uri))
                        return;
                    e.Cancel = true;
                    HandleLink(e.Uri, e.IsUserInitiated);
                };
                web.NavigationCompleted += (_, e) =>
                {
                    if (view != null && e.WebErrorStatus != Microsoft.Web.WebView2.Core.CoreWebView2WebErrorStatus.OperationCanceled)
                        status.Text = e.IsSuccess && e.HttpStatusCode < 400 ? new Uri(view.Source).IdnHost : "页面加载失败，请刷新";
                };
            }
            view.Navigate(AddressUrl);
        }
        catch (Exception) { if (!work.IsCancellationRequested) status.Text = "无法打开站内列表，请重试"; }
        finally { if (!work.IsCancellationRequested) refresh.IsEnabled = true; }
    }
}
