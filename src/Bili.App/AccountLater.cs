namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    // Called only after a click in the desktop UI. Use the official site's
    // own control for this video. No cookies or form tokens leave the page.
    public async Task<bool> ClickLaterAsync(string id)
    {
        if (!firstParty || ProfileName == null || !Address.Bv(id) || View is not { } page ||
            !Address.TryParse(page.Source, false, out var current) || current.Id != id)
            return false;
        return await MediaScriptAsync($$"""
            (() => {
                if (location.origin !== 'https://www.bilibili.com' || location.pathname.split('/')[2] !== '{{id}}')
                    return false;
                const action = document.querySelector('.video-watchlater .ops-watch-later');
                if (!action) return false;
                action.click();
                return true;
            })()
            """) == "true";
    }
}

internal sealed partial class Shell
{
    Button? laterAction;
    bool? savedToAccount;
    bool laterBusy;
    bool CanUseAccountLater => HasProfile && viewer != null && now?.Kind == MediaKind.Video && !playingFromCache &&
        web?.ProfileName == account!.Profile;

    void RefreshLaterAction()
    {
        if (laterAction == null || now == null)
            return;
        bool pending = HasProfile && now.Kind == MediaKind.Video && !playingFromCache && !shownStream && playerWork != null;
        bool online = CanUseAccountLater || pending;
        string label = online ? savedToAccount == true ? "已加入账号" : "稍后再看" :
            db.Contains(PageId.Later, now) ? "已加入本机" : "本机稍后再看";
        if (laterAction.Tag as string != label)
        {
            laterAction.Content = Label("Clock3", label, Body, 14, true, 18);
            laterAction.Tag = label;
        }
        Help(laterAction, online ? "账号稍后再看 · 加入或移出" : label);
        laterAction.IsEnabled = !laterBusy && !pending;
        if (watchDetails is { } details)
            FitWatchActions(details, details.ActionWidth);
    }

    async Task<LibraryPage> ReadPersonalAsync(BrowserContext context, PageId page, LibraryCursor? cursor, CancellationToken token)
    {
        var load = context.LibraryAsync(Handle, page, cursor, token);
        libraryReads.Add(load);
        try
        {
            return await load;
        }
        finally { libraryReads.Remove(load); }
    }

    async Task ChangeLaterAsync(Item item)
    {
        if (laterBusy || now?.PartKey != item.PartKey)
            return;
        if (!CanUseAccountLater || web is not { ProfileName: { } profile } host || playerWork == null)
        {
            Later(item);
            return;
        }
        var token = playerWork.Token;
        var user = viewer;
        bool Active() => !token.IsCancellationRequested && !closing && CanUseAccountLater && web == host && viewer == user;
        async Task<bool> ContainsAsync()
        {
            var list = await ReadPersonalAsync(SignedContext(profile), PageId.Later, null, token);
            if (Active() && laterSource is { Group: null } source && source.Profile == profile)
            {
                var items = list.Entries.Select(e => e.Media);
                ChangeLaterSource(LaterList(profile, source.Query, source.Query == "" ? items : LocalStore.Match(items, source.Query), list.Entries));
            }
            return list.Entries.Any(x => x.Media.Id == item.Id);
        }
        laterBusy = true;
        RefreshLaterAction();
        try
        {
            bool saved = await ContainsAsync();
            if (!Active())
                return;
            savedToAccount = saved;
            if (saved && !await Ask("移出账号稍后再看？", item.Title + " 将从 B 站账号的稍后再看列表移除。本机记录保留。", "移出"))
                return;
            if (!Active())
                return;
            pages[PageId.Later].FreshUntil = 0;
            if (!await host.ClickLaterAsync(item.Id))
            {
                if (Active())
                    Toast("当前页面没有可用的稍后再看按钮，请在站内管理中查看");
                return;
            }
            // A DOM click does not prove the service accepted the change.
            await Task.Delay(850, token);
            if (!Active())
                return;
            bool after = await ContainsAsync();
            if (!Active())
                return;
            savedToAccount = after;
            if (saved == after)
                Toast("未确认账号列表更新，请在稍后再看页刷新");
            else
                Toast(after ? "已加入 B 站账号稍后再看" : "已移出 B 站账号稍后再看");
            if (AccountMode && route == PageId.Later && miniMode)
                LoadLibrary(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!Active())
                return;
            if (ex is CatalogError { SessionExpired: true })
                ExpirePersonalLists(ex.Message);
            Toast(ex is CatalogError ? ex.Message : "无法确认账号列表，请稍后刷新");
        }
        finally
        {
            if (web == host)
            {
                laterBusy = false;
                RefreshLaterAction();
            }
        }
    }
}
