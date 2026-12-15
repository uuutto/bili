namespace Bili.Desktop;

internal sealed partial class Shell
{
    readonly HashSet<Task> libraryReads = [];
    bool LibraryRoute => route is PageId.Later or PageId.History or PageId.Dynamics || route == PageId.Live && List.Followed;
    bool AccountMode => LibraryRoute && HasProfile && !List.LocalOnly;

    void LibraryTabs(StackPanel tabs)
    {
        void TabButton(string label, bool active, Action action)
        {
            var b = Btn(null, label, action, active ? OnTab : Subtle, active ? Tab : Clear, label, 14, strong: active);
            b.Height = 34;
            b.Padding = Inset(11, 0);
            tabs.Children.Add(b);
        }
        TabButton(HasProfile ? "B 站账号" : "登录看账号", AccountMode, () =>
        {
            if (HasProfile)
                SelectLibrary(false);
            else
                AccountClick(accountButton);
        });
        TabButton("本机", !AccountMode, () => SelectLibrary(true));
        if (AccountMode)
            tabs.Children.Add(Btn("ExternalLink", AvailableWidth > 750 ? "站内管理" : null, OpenAccountPage, Subtle, tip: "查看完整站内列表并管理记录"));
    }

    void SelectLibrary(bool local)
    {
        if (route is not (PageId.Later or PageId.History) || local == !AccountMode)
            return;
        CancelBrowse();
        List.LocalOnly = local;
        List.Scroll = 0;
        List.Query = search.Text = "";
        RenderTopics();
        LocalPage();
    }
    void PlayFromList(Item item)
    {
        if (item.Kind == MediaKind.Post)
        {
            OpenPost(item.Id);
            return;
        }
        int position = AccountMode ? List.Personal.FirstOrDefault(e => e.Media == item)?.Seconds ?? 0 : 0;
        OpenItem(item, prefs.ResumePlayback && position > 0 ? position : null, allowResume: !AccountMode || route != PageId.History,
            later: route == PageId.Later ? LaterList(AccountMode ? account!.Profile : null, List.Query, List.Items, List.Personal) : null);
    }
    void FilterAccountItems()
    {
        var entries = List.Personal.Select(e => e.Media);
        List.Items = List.Query == "" ? entries.ToList() : LocalStore.Match(entries.ToList(), List.Query).ToList();
        ApplyFeed(true);
    }
    List<LibraryEntry>? accountRows;
    bool CanReuseLibrary(BrowseState state) => !checkingAccount && !endingSession && !state.Stale && state.Loaded &&
        viewer != null && state.ViewerId == viewer.Id && state.LibraryProfile == account?.Profile &&
        Environment.TickCount64 < Math.Min(state.FreshUntil, nextAccountCheck);

    void LoadLibrary(bool append)
    {
        if (!AccountMode || closing || fetching || append && List.Cursor == null)
            return;
        CancelBrowse();
        browseRequest = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = browseRequest.Token;
        int version = requestVersion;
        var page = route;
        var state = List;
        var profile = account!.Profile!;
        bool Active() => !closing && version == requestVersion && !token.IsCancellationRequested &&
            route == page && AccountMode && account?.Profile == profile;
        state.FreshUntil = 0;
        if (state.LibraryProfile != profile || state.ViewerId != viewer?.Id)
        {
            state.LibraryProfile = profile;
            state.Personal = [];
            state.Items = [];
            state.Cursor = null;
            state.Scroll = 0;
            state.Loaded = state.HasMore = false;
        }
        if (append)
            RememberScroll();
        state.Notice = "";
        fetching = true;
        loading?.Visible(true);
        advance!.IsEnabled = false;
        if (feedGrid?.Tag is Button more)
            more.IsEnabled = false;
        ApplyFeed(true);
        Safe(async () =>
        {
            try
            {
                var context = await ResolvePlaybackContextAsync(token);
                if (!Active())
                    return;
                var user = viewer?.Id;
                if (context.Profile != profile || user == null)
                    throw new CatalogError("当前账号待验证，请点击账号菜单刷新登录状态。");
                var cursor = append ? state.Cursor : AccountLibrary.Start(page, state.Filtered);
                if (page == PageId.History && !append && !historyTail.IsCompleted)
                {
                    await historyTail.WaitAsync(token);
                    if (!Active()) return;
                }
                var result = await ReadPersonalAsync(context, page, cursor, token);
                if (!Active() || user != viewer?.Id)
                    return;
                var rows = append ? state.Personal.Concat(result.Entries).DistinctBy(x => x.DynamicId == "" ? x.Media.PartKey : x.DynamicId).ToList() : result.Entries;
                bool added = !append || rows.Count > state.Personal.Count || result.Entries.Count == 0;
                if (page == PageId.Live)
                {
                    if (!append && !state.Filtered)
                        confirmedRooms.Clear();
                    confirmedRooms.UnionWith(result.Entries.Select(e => e.Media.Id));
                }
                if (append && accountRows == state.Personal) accountRows = rows;
                state.Personal = rows;
                state.ViewerId = user.Value;
                state.FreshUntil = Environment.TickCount64 + (page == PageId.Live ? 6_000 : 15_000);
                state.Cursor = added ? result.Next : null;
                state.HasMore = state.Cursor != null;
                state.Loaded = true;
                state.Stale = false;
                if (result.Unavailable > 0)
                    state.Notice = page == PageId.Dynamics ? "部分动态无法显示，可打开站内动态查看。" : "部分记录无法在客户端播放，可在站内管理中查看完整列表。";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!Active())
                    return;
                if (ex is CatalogError { SessionExpired: true })
                {
                    ExpirePersonalLists(ex.Message);
                    return;
                }
                state.Stale = true;
                state.Notice = ex is CatalogError ? ex.Message : "账号列表加载失败，请稍后刷新或打开站内管理。";
                if (state.Personal.Count > 0)
                    state.Notice += " 当前保留上次读取的账号记录。";
            }
            finally
            {
                if (Active())
                {
                    fetching = false;
                    loading?.Visible(false);
                    advance!.IsEnabled = true;
                    if (feedGrid?.Tag is Button button)
                        button.IsEnabled = true;
                    FilterAccountItems();
                }
            }
        });
    }

    void ExpirePersonalLists(string message)
    {
        // A -101 can arrive before the next account check. Do not display
        // any personal list while waiting for the profile to be verified.
        DropStandby();
        viewer = null;
        avatar = null;
        savedToAccount = null;
        accountFlyout?.Hide();
        nextAccountCheck = 0;
        accountMessage = message;
        RefreshAccountUI();
        ResetLibraries(message);
    }

    void ResetLibraries(string? expired = null)
    {
        accountRows = null;
        loadedCovers.Clear();
        ClearDecodedCovers();
        if (laterSource?.Profile != null)
            ChangeLaterSource(null);
        confirmedRooms.Clear();
        bool refresh = LibraryRoute && (expired == null || AccountMode);
        if (refresh)
            CancelBrowse();
        foreach (var id in new[] { PageId.Later, PageId.History, PageId.Dynamics, PageId.Live })
        {
            var state = pages[id];
            if (id == PageId.Live && !state.Followed || expired != null && state.LocalOnly)
                continue;
            state.Personal = [];
            state.LibraryProfile = null;
            state.Cursor = null;
            state.Items = [];
            state.Hidden = [];
            state.Filtered = state.LocalOnly = state.Loaded = state.HasMore = state.Stale = false;
            state.Query = state.Notice = "";
            state.Scroll = 0;
        }
        if (!closing && route == PageId.Live && !List.Followed && feedGrid != null)
        {
            RenderTopics();
            ApplyFeed(true);
        }
        if (refresh && !closing && feedGrid != null)
        {
            search.Text = "";
            RenderTopics();
            if (expired != null)
            {
                List.Stale = true;
                List.Notice = expired;
                ApplyFeed(false);
            }
            else
                LocalPage();
        }
    }
    async Task FinishLibraryReadsAsync()
    {
        if (libraryReads.Count > 0)
        {
            try
            {
                await Task.WhenAll(libraryReads.ToArray());
            }
            catch (Exception) { /* A cancelled or failed read has already closed its controller. */ }
        }
    }
}
