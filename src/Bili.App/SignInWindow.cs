using Microsoft.Web.WebView2.Core;
using LoginSurface = Microsoft.UI.Xaml.Controls.WebView2;

namespace Bili.Desktop;

/// <summary>Dedicated first-party sign-in surface. No bridge or scripts are installed on the sign-in page.</summary>
internal sealed class SignInWindow : Window
{
    readonly Grid layout = Matrix("*", "a * a");
    readonly Grid frame = Matrix();
    readonly TextBlock hint = Text("", 13, Subtle, false, 2);
    readonly Button verify;
    readonly Button refresh;
    readonly BrowserContext context;
    readonly CancellationTokenSource work = new();
    readonly TaskCompletionSource<AccountStatus?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Grid statusLayer = Matrix();
    // Bilibili's desktop layout needs the full login card in view, including
    // on a small display or when Windows display scaling is high.
    readonly Viewbox view = new() { Stretch = Stretch.Uniform };
    LoginSurface? browser;
    bool checking, loading, closed, ready;
    int attempt;
    nint Hwnd => WindowNative.GetWindowHandle(this);
    internal Task<AccountStatus?> Completion => result.Task;

    public SignInWindow(BrowserContext context, WindowId main)
    {
        this.context = context;
        Title = "哔哩哔哩账号登录 · bili";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "bili.ico"));
        var area = DisplayArea.GetFromWindowId(main, DisplayAreaFallback.Primary).WorkArea;
        double scale = Shell.GetDpiForWindow(Hwnd) / 96d;
        int width = Math.Min((int)(area.Width * .94), (int)(1060 * scale));
        int height = Math.Min((int)(area.Height * .94), (int)(810 * scale));
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min(width, (int)(645 * scale));
            presenter.PreferredMinimumHeight = Math.Min(height, (int)(550 * scale));
        }

        layout.Background = Paper;
        layout.RequestedTheme = Mode;
        var identity = Stack(10, true, MarkLogo(26), Text("登录哔哩哔哩", 18, Body, true));
        var site = Stack(6, true, Icon("ShieldCheck", Accent, 16), Text("passport.bilibili.com", 13, Subtle));
        refresh = Btn("RefreshCw", "刷新", Reload, Subtle, tip: "重新打开官方登录页", size: 13, icon: 15);
        var header = Split(identity, Stack(14, true, site, refresh));
        header.Margin = Inset(20, 10);
        layout.Add(header);
        frame.Background = White;
        frame.Add(view);
        statusLayer.Background = Soft;
        frame.Add(statusLayer);
        layout.Add(frame, 0, 1);
        verify = Primary("Check", "检查登录", () => _ = VerifyAsync());
        var cancel = Btn(null, "取消", Cancel, Subtle);
        var footer = Split(hint, Stack(8, true, cancel, verify), 12);
        footer.Margin = Inset(20, 14);
        layout.Add(footer, 0, 2);
        Content = layout;
        AppWindow.Closing += BeforeClose;
        layout.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) Cancel(); };
        ShowMessage("正在连接 B 站官方登录页…");
    }

    public void ShowLogin()
    {
        Activate();
        Reload();
    }
    void ShowMessage(string message)
    {
        statusLayer.Children.Clear();
        statusLayer.Visibility = Visibility.Visible;
        var notice = Text(message, 15, Subtle, false, 3);
        notice.TextAlignment = TextAlignment.Center;
        notice.HorizontalAlignment = Horizontal.Center;
        notice.Margin = new Thickness(40);
        statusLayer.Add(notice);
    }
    void Reload()
    {
        if (closed || checking)
            return;
        _ = LoadAsync();
    }
    async Task LoadAsync()
    {
        if (loading || closed)
            return;
        int seq = ++attempt;
        loading = true;
        verify.IsEnabled = false;
        refresh.IsEnabled = false;
        ready = false;
        hint.Text = "登录会保留在当前 Windows 用户下，可随时退出。";
        ShowMessage("正在连接 B 站官方登录页…");
        try
        {
            if (browser == null)
            {
                // A raw child HWND can sit behind WinUI's opaque XAML surface.
                // Put the first-party content in the composited visual tree.
                var surface = new LoginSurface { DefaultBackgroundColor = Colors.White, Width = 1044, Height = 635 };
                browser = surface;
                view.Child = surface;
                var web = await context.AttachAsync(surface, work.Token);
                if (closed || browser != surface)
                    return;
                web.NewWindowRequested += (sender, e) =>
                {
                    e.Handled = true;
                    if (!closed && AccountStatus.IsReturn(e.Uri))
                    {
                        DispatcherQueue.TryEnqueue(() => _ = VerifyAsync());
                        return;
                    }
                    if (!closed && e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) &&
                        Address.IsBili(u) && u.Scheme == "https" && !AccountStatus.IsPassport(e.Uri) &&
                        (u.AbsolutePath.StartsWith("/blackboard/privacy", StringComparison.Ordinal) ||
                         u.AbsolutePath.StartsWith("/protocal/", StringComparison.Ordinal) ||
                         u.AbsolutePath.StartsWith("/blackboard/protocal", StringComparison.Ordinal) ||
                         u.AbsolutePath.StartsWith("/blackboard/account", StringComparison.Ordinal)))
                        _ = Launcher.LaunchUriAsync(u);
                };
                web.NavigationStarting += (sender, e) =>
                {
                    if (!closed && AccountStatus.IsPassport(e.Uri))
                        return;
                    e.Cancel = true;
                    if (closed)
                        return;
                    if (AccountStatus.IsReturn(e.Uri))
                        DispatcherQueue.TryEnqueue(() => _ = VerifyAsync());
                    else
                        hint.Text = "已阻止离开官方登录页。完成验证后可点「检查登录」。";
                };
                web.NavigationCompleted += (_, e) =>
                {
                    if (closed || browser != surface)
                        return;
                    if (e.IsSuccess && e.HttpStatusCode is >= 200 and < 400 && AccountStatus.IsPassport(web.Source))
                    {
                        ready = true;
                        loading = false;
                        refresh.IsEnabled = verify.IsEnabled = !checking;
                        statusLayer.Visibility = Visibility.Collapsed;
                    }
                    else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        ShowFailure();
                };
                web.ProcessFailed += (_, e) =>
                {
                    if (closed || browser != surface || e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited))
                        return;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (closed || browser != surface)
                            return;
                        ReleaseBrowser();
                        ShowFailure();
                    });
                };
            }
            var current = browser.CoreWebView2;
            if (current.Source == AccountStatus.LoginPage)
                current.Reload();
            else
                current.Navigate(AccountStatus.LoginPage);
            await Task.Delay(TimeSpan.FromSeconds(20), work.Token);
            if (!closed && attempt == seq && !ready && !checking)
                ShowFailure();
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception e)
        {
            if (closed)
                return;
            App.Log(e);
            ReleaseBrowser();
            ShowFailure();
        }
    }
    void ShowFailure()
    {
        if (closed)
            return;
        loading = ready = false;
        refresh.IsEnabled = true;
        verify.IsEnabled = browser != null;
        ShowMessage("暂时无法显示登录页。请检查网络和 WebView2 后，点右上角刷新。");
    }
    internal async Task VerifyAsync()
    {
        if (closed || checking)
            return;
        checking = true;
#if BILI_QA
        VerificationsForTest++;
#endif
        verify.IsEnabled = refresh.IsEnabled = false;
        hint.Text = "正在向 B 站确认当前账号…";
        try
        {
            var status = await context.CheckAsync(Hwnd, work.Token);
            if (closed)
                return;
            if (status.State == LoginState.Verified)
            {
                Finish(status);
                return;
            }
            hint.Text = status.State == LoginState.Guest
                ? "尚未登录。扫码后请在手机确认，再点「检查登录」。"
                : "暂时无法确认账号，请稍后再点「检查登录」。";
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception error)
        {
            if (!closed)
            {
                App.Log(error);
                hint.Text = "检查失败，请稍后重试。";
            }
        }
        finally
        {
            checking = false;
            if (!closed)
            {
                loading = false;
                verify.IsEnabled = refresh.IsEnabled = true;
            }
        }
    }
    void BeforeClose(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (closed)
            return;
        e.Cancel = true;
        DispatcherQueue.TryEnqueue(Cancel);
    }
    void ReleaseBrowser()
    {
        var old = browser;
        browser = null;
        try
        {
            if (old != null)
            {
                view.Child = null;
                old.Close();
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }
    public void Cancel() => Finish(null);
    void Finish(AccountStatus? value)
    {
        if (closed)
            return;
        closed = true;
        work.Cancel();
        ReleaseBrowser();
        AppWindow.Closing -= BeforeClose;
        result.TrySetResult(value);
        Close();
        work.Dispose();
    }
#if BILI_QA
    internal void FinishForTest(AccountStatus fixture) => Finish(fixture);
    internal FrameworkElement WebElement => browser!;
    internal Button RefreshButton => refresh;
    internal int Attempt => attempt;
    internal Button CheckButton => verify;
    internal void TriggerReturnForTest() => CheckView!.Navigate("https://www.bilibili.com/");
    internal int VerificationsForTest
    {
        get; private set;
    }
    internal bool CheckInProgress => checking;
    internal WebView? CheckView => browser?.CoreWebView2;
    internal bool Rendered => ready && browser is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } && statusLayer.Visibility == Visibility.Collapsed;
    internal string HintText => hint.Text;
#endif
}
