using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
    public async Task<ReactionState> RelationAsync(nint window, long aid, CancellationToken token)
    {
        var url = $"https://api.bilibili.com/x/web-interface/archive/relation?aid={aid}";
        return VideoSocial.Relation(await ReadAccountAsync(window, url, 65536, token));
    }

    public async Task<VideoFolder[]> VideoFoldersAsync(nint window, long uid, long aid, CancellationToken token)
    {
        var url = AccountLibrary.FolderUrl(uid) + $"&type=2&rid={aid}";
        return VideoSocial.Folders(await ReadAccountAsync(window, url, 1048576, token));
    }

    // A one-use, invisible controller verifies the active UID immediately before
    // a write. No credential or Cookie header crosses into application code.
    public async Task SubmitAsync(nint window, long uid, VideoPost post, CancellationToken token)
    {
        if (Guest || uid <= 0) throw new CatalogError("请先登录。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        var ct = timeout.Token;
        var (env, controller) = await OpenAsync(window, ct);
        try
        {
            var web = controller.CoreWebView2;
#if BILI_QA
            // Test builds can never send a real account write.
            const string origin = "https://test-session.invalid";
            AttachSocialFixture(env, web);
#else
            const string origin = "https://api.bilibili.com";
#endif
            string nav = origin + "/x/web-interface/nav";
            string url = origin + post.Path;
            var verified = new TaskCompletionSource<AccountStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool sent = false;
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.NavigationStarting += (_, e) =>
            {
                if (sent || e.Uri != nav || e.IsRedirected) { e.Cancel = true; timeout.Cancel(); }
            };
            web.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            web.WebResourceResponseReceived += async (_, e) =>
            {
                if (ct.IsCancellationRequested) return;
                bool check = !sent && e.Request.Uri == nav && e.Request.Method == "GET";
                if (!check && !(sent && e.Request.Uri == url && e.Request.Method == "POST")) return;
                try
                {
                    if (e.Response.StatusCode != 200) throw new InvalidDataException();
                    var bytes = await ReadBodyAsync(e.Response, 262144, ct);
                    if (check) verified.TrySetResult(AccountStatus.Parse(bytes));
                    else reply.TrySetResult(bytes);
                }
                catch (Exception)
                {
                    if (check) verified.TrySetResult(AccountStatus.Unknown);
                    else reply.TrySetException(new CatalogError("未能确认提交结果，请刷新后检查。"));
                }
            };
            web.NavigateWithWebResourceRequest(env.CreateWebResourceRequest(nav, "GET", null,
                "Cache-Control: no-cache\r\nAccept: application/json\r\n"));
            if (!await loaded.Task.WaitAsync(ct) || web.Source != nav || (await verified.Task.WaitAsync(ct)).User?.Id != uid)
                throw new CatalogError("账号已变化，请刷新登录状态。");
            ct.ThrowIfCancellationRequested();
            sent = true;
            // Only the fixed API origin and typed paths are used. Encode text
            // as form data and JSON, never as a fragment of executable script.
            var submitted = await web.ExecuteScriptAsync($$"""
                (() => {
                  if (location.href !== {{JsonSerializer.Serialize(nav)}}) return false;
                  const csrf = document.cookie.split('; ').find(v => v.startsWith('bili_jct='))?.slice(9);
                  if (!csrf) return false;
                  const body = new URLSearchParams({{JsonSerializer.Serialize(post.Form)}});
                  body.set('csrf',csrf);
                  fetch({{JsonSerializer.Serialize(post.Path)}}, {
                    method:'POST', body, credentials:'same-origin', redirect:'error', cache:'no-store'
                  }).then(r=>r.text()).catch(()=>{});
                  return true;
                })()
                """).AsTask().WaitAsync(ct);
            if (submitted != "true") throw new CatalogError("无法验证账号，请刷新登录状态。");
            VideoSocial.Success(await reply.Task.WaitAsync(ct));
        }
        finally { controller.Close(); }
    }
}
