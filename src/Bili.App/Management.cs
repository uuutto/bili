using Windows.Storage;
using Windows.Storage.Pickers;
using Microsoft.Web.WebView2.Core;

namespace Bili.Desktop;

internal sealed partial record BrowserContext
{
    internal async Task ClearDiskCache(nint owner, CancellationToken token)
    {
        var (_, controller) = await OpenAsync(owner, token);
        try
        {
            await controller.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
        }
        finally { controller.Close(); }
    }
}

internal sealed partial class Shell
{
    bool installing;
    async Task CheckUpdate()
    {
        if (installing) return;
        const string github = "https://github.com/uuutto/bili/releases/latest/download/release.json";
        var address = new TextBox { Text = github, MaxLength = 1024 };
        AutomationProperties.SetName(address, "更新清单地址");
        if (await Dialog("检查更新", Stack(12, false,
            Text("当前版本 " + typeof(App).Assembly.GetName().Version!.ToString(3), 15, Body, true),
            Text("默认从 GitHub 的 uuutto/bili 获取版本信息。请只使用可信的 HTTPS 地址。程序包未签名，摘要仅用于检查下载完整性。", 13, Subtle, false, 5),
            address), "检查") != ContentDialogResult.Primary) return;
        Uri manifest;
        try { manifest = CacheQueue.VerifiedUrl(address.Text); }
        catch (InvalidDataException) { Toast("请输入有效的 HTTPS 更新清单地址"); return; }
        installing = true;
        try
        {
            // Release assets live on GitHub's CDN. Never forward account state.
            using var client = manifest.AbsoluteUri == github
                ? new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 4 })
                : Catalog.CreateHttp();
            if (manifest.AbsoluteUri == github) client.DefaultRequestHeaders.UserAgent.ParseAdd("bili-desktop/2.0");
            client.Timeout = TimeSpan.FromMinutes(4);
            var release = await ReleaseInfo.Read(client, manifest, lifetime.Token);
            var current = typeof(App).Assembly.GetName().Version!;
            if (Version.Parse(release.Version) <= current) { Toast("当前版本已是此来源的最新版本"); return; }
            var info = Stack(9, false, Text(manifest.IdnHost, 14, Accent, true), Text(release.Notes, 14, Body, false, 8),
                Text("选择目录后会下载并解压到独立文件夹。请关闭旧版再启动新版。便携模式需要另外迁移数据。", 13, Subtle, false, 4));
            if (await Dialog("发现 bili " + release.Version, info, "选择目录") != ContentDialogResult.Primary) return;
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, Handle);
            var folder = await picker.PickSingleFolderAsync();
            if (folder == null || closing) return;
            Toast("正在下载新版，请保持客户端运行");
            var path = await release.Install(client, manifest, folder.Path, lifetime.Token);
            if (!closing) await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path));
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception) { if (!closing) Toast("更新失败，请检查来源、网络、磁盘空间和文件校验值"); }
        finally { installing = false; }
    }

    async Task ExportOptions()
    {
        var picker = new FileSavePicker { SuggestedFileName = "bili-settings" };
        picker.FileTypeChoices.Add("bili 设置", new List<string> { ".json" });
        InitializeWithWindow.Initialize(picker, Handle);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        await FileIO.WriteBytesAsync(file, PreferenceBackup.Encode(prefs));
        Toast("已导出设置和过滤规则");
    }
    async Task ImportOptions()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, Handle);
        if (await picker.PickSingleFileAsync() is not { } file) return;
        Preferences next;
        try
        {
            if ((await file.GetBasicPropertiesAsync()).Size > 1048576) throw new InvalidDataException();
            next = PreferenceBackup.Decode(await File.ReadAllBytesAsync(file.Path), prefs);
        }
        catch (Exception) { Toast("无法读取配置，请选择 bili 导出的 JSON 文件"); return; }
        if (!await Ask("应用这份设置？", $"将替换外观、播放和过滤偏好，含 {next.Words.Length + next.DescriptionWords.Length} 个关键词及 {next.BlockedAuthors.Length} 个屏蔽 UID。保留账号、历史、队列和缓存。", "导入")) return;
        SetPreference(next, true);
        SetRefreshMode();
        Help(backInMini, "还原正在播放的小窗  " + KeyFor(VirtualKey.P));
        mini?.RestoreHint(KeyFor(VirtualKey.P));
        if (web != null) web.Options = prefs;
        if (shownStream) AttachPlayerBar();
        RenderSettings();
        Toast("设置已导入，部分播放选项在下次打开视频时生效");
    }

    async Task Diagnose()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var body = Stack(10);
        async Task<string> Test(string url)
        {
            try
            {
                using var req = Catalog.Request(new Uri(url));
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                return (int)res.StatusCode switch
                {
                    403 or 412 or 429 => "请求受限",
                    >= 200 and < 400 => "可连接",
                    _ => "HTTP " + (int)res.StatusCode
                };
            }
            catch (OperationCanceledException) { return "超时"; }
            catch (HttpRequestException) { return "连接失败"; }
        }
        var results = await Task.WhenAll(Test("https://www.bilibili.com/"), Test("https://api.bilibili.com/x/web-interface/nav"));
        if (closing) return;
        body.Children.Add(Split(Text("站点连接", 14, Body), Text(results[0], 14, Subtle)));
        body.Children.Add(Split(Text("接口连接", 14, Body), Text(results[1], 14, Subtle)));
        body.Children.Add(Split(Text("客户端账号", 14, Body), Text(viewer != null ? "已验证" : HasProfile ? "待验证" : "访客", 14, Subtle)));
        body.Children.Add(Text("仅检查公开地址的连接状态。账号沿用最近一次验证结果。", 13, Subtle, false, 3));
        await Dialog("网络诊断", body, close: "关闭");
    }

    async Task CleanCaches()
    {
        var thumbs = new CheckBox { Content = "封面缩略图" };
        var feeds = new CheckBox { Content = "公开列表快照" };
        var browser = new CheckBox { Content = "当前播放环境的网页磁盘缓存", IsEnabled = now == null && !checkingAccount };
        if (await Dialog("缓存清理", Stack(8, false, thumbs, feeds, browser,
            Text("保留视频、原始封面、登录和历史。停止播放后可清理网页缓存。", 13, Subtle, false, 3)), "清理") != ContentDialogResult.Primary) return;
        if (feeds.IsChecked == true) { recentTopics.Clear(); recentVideo = null; db.ClearBrowse(); }
        if (thumbs.IsChecked == true)
        {
            ClearDecodedCovers();
            await Task.Run(() => covers.Trim(0));
        }
        if (browser.IsChecked == true && browser.IsEnabled && now == null && !closing)
        {
            DropStandby();
            var task = PlaybackContext().ClearDiskCache(Handle, lifetime.Token);
            libraryReads.Add(task);
            try { await task; }
            finally { libraryReads.Remove(task); }
        }
        if (!closing) Toast("已完成所选缓存清理");
    }

    void Maintenance(StackPanel list)
    {
        list.Children.Add(Setting("缓存清理", "分别清理封面、列表和网页缓存。", Plain("Trash2", "选择", () => Safe(CleanCaches))));
        list.Children.Add(Setting("配置备份", "包括外观、播放偏好、快捷键和过滤规则，包含规则中的 UID。", Stack(5, true,
            Plain(null, "导出", () => Safe(ExportOptions)), Plain(null, "导入", () => Safe(ImportOptions)))));
        list.Children.Add(Setting("网络诊断", "检查站点连接、接口响应和本机登录状态。", Plain("RefreshCw", "检查", () => Safe(Diagnose))));
        list.Children.Add(Setting("应用更新", "使用指定更新源检查并安装新版本。", Plain("Download", "检查更新", () => Safe(CheckUpdate))));
    }

    async Task RecoverPlayback()
    {
        var saved = db.TakeRecovery();
        if (saved == null || !prefs.StoreHistory || !prefs.ResumePlayback) return;
        await Task.Yield();
        if (closing || modal || now != null) return;
        if (await Ask("恢复上次未正常结束的播放？", ResumeTitle(saved.Media) + "    ·    " + Display.Duration(saved.Seconds), "继续观看"))
            OpenItem(saved.Media, saved.Seconds);
    }
}
