using System.Globalization;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    readonly Button accountButton = Btn("CircleUserRound", "登录", fg: Accent, bg: Mark, tip: "登录哔哩哔哩");
    AccountLedger? account;
    SignInWindow? loginWindow;
    Viewer? viewer;
    BitmapImage? avatar;
    Flyout? accountFlyout;
    Task? accountOperation;
    bool checkingAccount, endingSession;
    long nextAccountCheck;
    string accountMessage = "";
    string? badgeKey;
    bool HasProfile => account?.Active == true && !endingSession;

    string AccountDirectory()
    {
#if BILI_QA
        if (Environment.GetEnvironmentVariable("BILI_QA") != null)
            return Path.Combine(db.Root, "WebAccounts");
#endif
        // Even with portable.flag the authenticated browser never travels with the application.
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "bili", "WebAccounts", Address.Hash(db.Root.ToUpperInvariant())[..24]);
    }

    BrowserContext SignedContext(string profile) => new(account!.BrowserRoot, profile);
    BrowserContext PlaybackContext() => HasProfile
        ? SignedContext(account!.Profile!) : new BrowserContext(Path.Combine(db.Root, "Player"));
    async Task<BrowserContext> ResolvePlaybackContextAsync(CancellationToken token)
    {
        // Resolve restored and aged sessions before creating a new controller.
        // No background polling timer is needed.
        if (HasProfile && !checkingAccount && Environment.TickCount64 >= nextAccountCheck)
            RunAccount(() => ValidateAccountAsync(false));
        if (HasProfile && checkingAccount && accountOperation is { } pending && loginWindow == null)
            await pending.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        return PlaybackContext();
    }

    void StartAccount()
    {
        try
        {
            account = new AccountLedger(AccountDirectory());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            accountMessage = "无法读取账号目录，请确认本机用户目录可写。";
        }
        RefreshBadge();
        if (LibraryRoute)
            RenderTopics();
        if (account?.NeedsCleanup == true)
            RunAccount(ClearProfileAsync);
        else if (HasProfile && !prefs.StartLocal)
            RunAccount(() => ValidateAccountAsync(false));
    }

    void RunAccount(Func<Task> work)
    {
        if (closing || checkingAccount)
            return;
        accountOperation = AccountTaskAsync(work);
    }
    async Task AccountTaskAsync(Func<Task> work)
    {
        checkingAccount = true;
        RefreshBadge();
        try
        {
            await work();
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception e)
        {
            App.Log(e);
            accountMessage = account?.NeedsCleanup == true
                ? "上次会话清理未完成。点账号入口重试。"
                : "暂时无法处理账号。请检查网络、WebView2 和本机目录权限。";
            if (!closing)
                Toast(accountMessage);
        }
        finally
        {
            checkingAccount = false;
            if (!closing)
                RefreshAccountUI();
        }
    }
    void RefreshAccountUI()
    {
        badgeKey = null;
        RefreshBadge();
        RefreshLaterAction();
        RefreshReactions();
        if (route == PageId.Settings && !OnWatch && !modal)
            RenderSettings();
        ScheduleInputRegions();
    }
    void RefreshBadge()
    {
        bool wide = width >= 760;
        string text = loginWindow != null ? "登录中" : checkingAccount ? "处理中" :
            account?.NeedsCleanup == true ? "重试" : HasProfile ? viewer == null ? "待验证" : ClipText(viewer.Name, 6) : "登录";
        string key = $"{wide}/{text}/{viewer?.Id}/{avatar != null}";
        if (key == badgeKey)
            return;
        badgeKey = key;
        var who = viewer;
        if (who != null && !endingSession)
        {
            var photo = Avatar(who, 27);
            accountButton.Content = wide ? Stack(7, true, photo, Text(text, 13, Body, true)) : photo;
            accountButton.Background = Soft;
            accountButton.Padding = Inset(wide ? 8 : 4, 0);
            Help(accountButton, $"{who.Name} · 账号管理");
        }
        else
        {
            accountButton.Background = Mark;
            accountButton.Content = Label("CircleUserRound", wide ? text : null, Accent, 14, true, 18);
            accountButton.Padding = Inset(wide ? 11 : 8, 0);
            Help(accountButton, text == "登录" ? "登录哔哩哔哩" : text + " · 账号管理");
        }
    }

    FrameworkElement Avatar(Viewer user, double size)
    {
        var initial = Text(StringInfo.GetNextTextElement(user.Name), size * .41, OnAccent, true);
        initial.HorizontalAlignment = Horizontal.Center;
        var panel = PanelOf(initial, Accent, (int)Math.Ceiling(size / 2));
        panel.Height = panel.Width = size;
        if (avatar != null)
            panel.Child = new Image { Source = avatar, Stretch = Stretch.UniformToFill };
        return panel;
    }
    async Task LoadAvatarAsync(Viewer user)
    {
        if (!Address.IsImageUrl(user.Face, out var url))
            return;
        try
        {
            string link = url.AbsoluteUri;
            if (url.Query == "" && !url.AbsolutePath.Contains('@') && url.IdnHost.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase))
                link += "@112w_112h_1c.jpg";
            var picture = await covers.OriginalAsync(link, lifetime.Token);
            if (closing || viewer != user)
                return;
            var image = await Decode(picture.Bytes, 112);
            if (closing || viewer != user)
                return;
            avatar = image;
            RefreshBadge();
        }
        catch (Exception) { /* The name remains visible if the public avatar cannot be loaded. */ }
    }

    void AccountClick(FrameworkElement anchor)
    {
        if (closing || modal)
            return;
        if (loginWindow != null)
        {
            loginWindow.Activate();
            return;
        }
        if (checkingAccount)
        {
            Toast("正在处理账号，请稍候。");
            return;
        }
        if (!HasProfile)
        {
            RunAccount(SignInAsync);
            return;
        }
        var content = Stack(12);
        content.Width = 272;
        content.RequestedTheme = Mode;
        if (viewer is { } me)
        {
            var copy = Stack(3, false, Text(me.Name, 16, Body, true), Text($"UID {me.Id}", 13, Subtle));
            var summary = Matrix("a *", "a");
            summary.ColumnSpacing = 12;
            summary.Add(Avatar(me, 42));
            summary.Add(copy, 1);
            content.Children.Add(summary);
        }
        else
            content.Children.Add(Text("等待验证 B 站账号", 16, Body, true));
        content.Children.Add(Text(accountMessage.Length > 0 ? accountMessage :
            "动态、直播关注、稍后再看和播放历史使用此账号。本机记录可单独查看。", 13, Subtle, false, 0));
        // A windowed flyout stays above the native WebView2 child while the
        // user manages their account without pausing the video.
        var fly = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, Content = content, ShouldConstrainToRootBounds = false };
        accountFlyout = fly;
        fly.Closed += (_, _) => { if (accountFlyout == fly) accountFlyout = null; };
        void Option(string icon, string title, Action action, bool danger = false)
        {
            var entry = Btn(icon, title, () =>
            {
                fly.Hide();
                DispatcherQueue.TryEnqueue(() => { if (!closing && !modal) action(); });
            }, danger ? Danger : Body);
            entry.HorizontalAlignment = Horizontal.Stretch;
            entry.HorizontalContentAlignment = Horizontal.Left;
            content.Children.Add(entry);
        }
        content.Children.Add(Rule());
        if (now is { } video && (web != null && web.ProfileName != account!.Profile || nativeStream != null && HasProfile && nativeStream.Profile != account!.Profile))
            Option("CirclePlay", "用当前账号重新播放", () =>
            {
                if (now != video)
                    return;
                OpenItem(video, RetryPosition(), keepWindow: true, forceWeb:web != null);
            });
        if (viewer is { } owner)
        {
            Option("Favorite", "我的收藏夹", () => Safe(BrowseFavorites));
            Option("Heart", "我的关注", () =>
            {
                if (viewer == owner && HasProfile)
                    OpenSite(PageId.Live, $"https://space.bilibili.com/{owner.Id}/relation/follow", "我的关注");
            });
            Option("CircleUserRound", "我的主页", () =>
            {
                if (viewer == owner && HasProfile)
                    OpenSite(PageId.Live, $"https://space.bilibili.com/{owner.Id}", "我的主页");
            });
        }
        Option("RefreshCw", "刷新账号状态", () => RunAccount(() => ValidateAccountAsync(true)));
        Option("LogOut", "退出登录", () => Safe(ConfirmLogoutAsync), true);
        fly.ShowAt(anchor);
    }

    FrameworkElement AccountSettings()
    {
        var manage = Btn("CircleUserRound", HasProfile ? "管理账号" : "登录", fg: Accent, bg: Mark);
        manage.Click += (_, _) => AccountClick(manage);
        var name = viewer == null ? (HasProfile ? "上次登录待验证" : "登录哔哩哔哩") : $"{viewer.Name}  ·  UID {viewer.Id}";
        var note = accountMessage.Length > 0 ? accountMessage : viewer != null
            ? "登录会话仅保留在此 Windows 用户下。账号与本机记录分开显示。"
            : "使用 B 站官方页面登录。可查看动态、直播关注、稍后再看和播放历史。";
        return Setting(name, note, manage);
    }

    async Task SignInAsync()
    {
        account ??= new AccountLedger(AccountDirectory());
        if (account.Active)
        {
            await ValidateAccountAsync(true);
            return;
        }
        if (account.NeedsCleanup)
            await ClearProfileAsync();
        if (closing)
            return;
        DropStandby();
        var profile = account.Begin();
        accountMessage = "";
        try
        {
            loginWindow = new SignInWindow(SignedContext(profile), AppWindow.Id);
            RefreshBadge();
            loginWindow.ShowLogin();
            var status = await loginWindow.Completion;
            if (closing || status == null)
                return;
            account.Commit(profile, status);
            AcceptViewer(status.User!);
            ResetLibraries();
            Toast(prefs.NativeVod ? "已登录。下次原生点播将使用账号可用画质。" : web != null ? "已登录。下次播放使用此账号，也可在账号菜单中重新播放。" : "已登录 · " + viewer!.Name);
        }
        finally
        {
            loginWindow?.Cancel();
            loginWindow = null;
            if (account.NeedsCleanup)
                await ClearProfileAsync();
        }
    }

    void AcceptViewer(Viewer me)
    {
        if (viewer?.Id != me.Id)
            DropStandby();
        accountMessage = "";
        nextAccountCheck = Environment.TickCount64 + 30 * 60 * 1000;
        if (viewer == me && avatar != null)
            return;
        viewer = me;
        avatar = null;
        _ = LoadAvatarAsync(me);
    }

    async Task ValidateAccountAsync(bool report)
    {
        if (!HasProfile)
            return;
        nextAccountCheck = Environment.TickCount64 + 60 * 1000;
        var profile = account!.Profile!;
        var status = await SignedContext(profile).CheckAsync(Handle, lifetime.Token);
        if (closing || account.Profile != profile || !HasProfile)
            return;
        if (status is { State: LoginState.Verified, User: { } me })
        {
            bool userChanged = viewer?.Id != me.Id;
            AcceptViewer(me);
            if (userChanged && (report || pages.Values.Any(state => state.Personal.Count > 0)))
                ResetLibraries();
            if (report)
                Toast("已确认登录 · " + me.Name);
        }
        else if (status.State == LoginState.Guest)
        {
            await ClearProfileAsync();
            if (!closing)
                Toast("登录已过期。点击右上角「登录」重新扫码，本机历史仍保留。");
        }
        else
        {
            accountMessage = "暂时无法确认账号。登录资料已保留，联网后可点「刷新账号状态」。";
            DropStandby();
            viewer = null;
            avatar = null;
            ResetLibraries();
            if (report)
                Toast(accountMessage);
        }
    }
    async Task ConfirmLogoutAsync()
    {
        if (checkingAccount || closing || !HasProfile)
            return;
        var old = account!.Profile;
        bool playing = web?.ProfileName == old || nativeProfile == old;
        if (!await Ask("退出此设备上的登录？", (playing ? "这会结束当前的在线播放。" : "") +
            "将清除此设备上 bili 的账号会话。本机历史、稍后再看、关注和缓存仍会保留。", "退出登录"))
            return;
        if (closing || account.Profile != old)
            return;
        RunAccount(async () => { await ClearProfileAsync(); if (!closing) Toast("已退出登录"); });
    }

    async Task ClearProfileAsync()
    {
        if (account?.Profile is not string profile)
            return;
        endingSession = true;
        try
        {
            DropStandby();
            accountFlyout?.Hide();
            libraryWindow?.Close();
            if (web?.ProfileName == profile || nativeProfile == profile)
                EndPlayback();
            CloseDiscussion();
            await EndNativeReports(false);
            account.Retire(profile);
            ResetLibraries();
            await standby.DrainAsync();
            await FinishLibraryReadsAsync();
            viewer = null;
            avatar = null;
            if (!closing)
                RefreshBadge();
            await SignedContext(profile).ClearAsync(Handle);
            account.Erased(profile);
            nextAccountCheck = 0;
            accountMessage = "";
        }
        finally { endingSession = false; }
    }
}
