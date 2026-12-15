namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
#if BILI_QA
    internal static int[] RankTestProcesses = [];
#endif

    // Load the public chart once as a guest. Its own page fetches the list.
    // No access to account data, scripts from the host or synthetic API calls.
    public static async Task<BrowseResult> RankingAsync(nint window, string root, CancellationToken token)
    {
        string page = AccountLibrary.PageUrl(PageId.Ranking);
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Fail(bool limited = false) => completion.TrySetException(new CatalogError(limited ?
            "B 站暂时限制访问排行榜，请稍后再试。" : "暂时无法加载全站榜，请稍后刷新或打开站内榜单。", limited));
        try
        {
            var (_, controller) = await new BrowserContext(root).OpenAsync(window, token);
            try
            {
                var web = controller.CoreWebView2;
                web.IsMuted = true;
                web.NewWindowRequested += (_, e) => e.Handled = true;
                web.NavigationStarting += (_, e) =>
                {
                    if (e.Uri != page)
                        e.Cancel = true;
                };
                web.NavigationCompleted += (_, e) =>
                {
                    if (!e.IsSuccess || e.HttpStatusCode >= 400)
                        Fail(e.HttpStatusCode is 403 or 412 or 429);
                };
                web.WebResourceResponseReceived += async (_, e) =>
                {
                    if (completion.Task.IsCompleted || token.IsCancellationRequested)
                        return;
                    try
                    {
                        var url = e.Request.Uri;
                        if (e.Request.Method != "GET" || !AccountStatus.IsHost(url, "api.bilibili.com") ||
                            new Uri(url).AbsolutePath != "/x/web-interface/ranking/v2")
                            return;
                        if (e.Response.StatusCode != 200)
                        {
                            Fail(e.Response.StatusCode is 403 or 412 or 429);
                            return;
                        }
                        completion.TrySetResult(await ReadBodyAsync(e.Response, 8 * 1024 * 1024, token));
                    }
                    catch (Exception) { if (!token.IsCancellationRequested) Fail(); }
                };
                web.Navigate(page);
                var bytes = await completion.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
#if BILI_QA
                RankTestProcesses = web.Environment.GetProcessInfos().Select(p => (int)p.ProcessId).ToArray();
#endif
                return await Task.Run(() => Catalog.ParseRanking(bytes), token);
            }
            finally { controller.Close(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (CatalogError) { throw; }
        catch (Exception) { throw new CatalogError("无法载入排行榜，请检查网络或打开站内榜单。"); }
    }
}
