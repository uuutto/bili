namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
    public async Task<FavoriteFolder[]> FoldersAsync(nint owner, long uid, CancellationToken token)
    {
        var bytes = await ReadAccountAsync(owner, AccountLibrary.FolderUrl(uid), AccountLibrary.MaxBytes, token);
        return await Task.Run(() => AccountLibrary.Folders(bytes), token);
    }
    public async Task<FavoritePage> FavoritesAsync(nint owner, long folder, int page, CancellationToken token)
    {
        var bytes = await ReadAccountAsync(owner, AccountLibrary.FavoriteUrl(folder, page), AccountLibrary.MaxBytes, token);
        return await Task.Run(() => AccountLibrary.Favorites(bytes), token);
    }
}

internal sealed partial class Shell
{
    void AuthorPage(Item item)
    {
        if (item.AuthorId > 0)
            OpenSite(PageId.Live, $"https://space.bilibili.com/{item.AuthorId}", "UP 主主页");
    }

    async Task BrowseFavorites()
    {
        if (closing || modal || account?.Profile is not string profile || viewer is not { } me || !HasProfile) return;
        var context = SignedContext(profile);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = stop.Token;
        bool Active() => !token.IsCancellationRequested && !closing && account?.Profile == profile && viewer?.Id == me.Id && HasProfile;
        var folders = new ComboBox { HorizontalAlignment = Horizontal.Stretch, PlaceholderText = "选择收藏夹" };
        var searchBox = new TextBox { PlaceholderText = "搜索已加载的标题、UP 主或 BV 号", MaxLength = 100 };
        var list = new ListView { Height = Math.Clamp(height - 440, 128, 320), SelectionMode = ListViewSelectionMode.Single };
        var status = Text("正在读取收藏夹…", 13, Subtle, false, 2);
        var more = Btn(null, "加载更多", fg: Accent);
        var manage = Btn("ExternalLink", "站内管理", fg: Accent);
        more.Visible(false);
        var body = Stack(9, false, Split(folders, manage), searchBox, list, Split(status, more));
        body.Width = Math.Clamp(width - 140, 280, 460);
        var result = Dialog("我的收藏夹", body, "播放");
        if (currentDialog is not { } dialog) return;
        dialog.IsPrimaryButtonEnabled = false;
        bool official = false;
        manage.Click += (_, _) => { official = true; dialog.Hide(); };
        var items = new List<Item>();
        Item[] visible = [];
        int page = 0;
        void Filter()
        {
            visible = searchBox.Text.Trim().Length == 0 ? items.ToArray() : LocalStore.Match(items, searchBox.Text).ToArray();
            list.ItemsSource = visible.Select(i => i.Title + "    ·    " + i.Author).ToArray();
            list.SelectedIndex = -1;
            dialog.IsPrimaryButtonEnabled = false;
            status.Text = items.Count == 0 ? "暂无可播放的视频" : $"显示 {visible.Length} 条 · 已加载 {items.Count} 条";
        }
        searchBox.TextChanged += (_, _) => { if (items.Count > 0) Filter(); };
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
        async Task Load(bool initial, bool append = false)
        {
            if (!Active()) return;
            more.Visible(false);
            folders.IsEnabled = false;
            if (!append)
            {
                items.Clear();
                page = 0;
                searchBox.Text = "";
                Filter();
            }
            status.Text = "正在读取…";
            try
            {
                if (initial)
                {
                    var all = await context.FoldersAsync(Handle, me.Id, token);
                    if (!Active()) return;
                    folders.ItemsSource = all;
                    if (all.Length == 0) { status.Text = "暂无收藏夹，可前往站内管理"; return; }
                    folders.SelectedIndex = 0;
                }
                if (folders.SelectedItem is not FavoriteFolder folder) return;
                var data = await context.FavoritesAsync(Handle, folder.Id, page + 1, token);
                if (!Active()) return;
                page++;
                var known = items.Select(i => i.Key).ToHashSet();
                items.AddRange(data.Videos.Where(i => known.Add(i.Key)));
                Filter();
                more.Visible(data.More && page < 500);
            }
            catch (OperationCanceledException) when (!Active()) { }
            catch (Exception error)
            {
                if (!Active()) return;
                if (error is CatalogError { SessionExpired: true } expired)
                {
                    dialog.Hide();
                    ExpirePersonalLists(expired.Message);
                    return;
                }
                status.Text = error is CatalogError ? error.Message : "读取失败，请稍后重试或前往站内管理";
            }
            finally { folders.IsEnabled = true; }
        }
        async void Run(bool initial, bool append = false)
        {
            var read = Load(initial, append);
            libraryReads.Add(read);
            try { await read; }
            finally { libraryReads.Remove(read); }
        }
        folders.SelectionChanged += (_, _) => { if (folders.IsEnabled && folders.SelectedIndex >= 0) Run(false); };
        more.Click += (_, _) => Run(false, true);
        Run(true);
        var choice = await result;
        bool valid = Active();
        stop.Cancel();
        if (!valid) return;
        if (official)
            OpenSite(PageId.Live, $"https://space.bilibili.com/{me.Id}/favlist", "管理收藏夹");
        else if (choice == ContentDialogResult.Primary && folders.SelectedItem is FavoriteFolder selected &&
            list.SelectedIndex >= 0 && list.SelectedIndex < visible.Length)
            OpenItem(visible[list.SelectedIndex], later: new LaterSource(profile, searchBox.Text, visible, [], selected.Title));
    }
}
