#if BILI_QA
using Microsoft.Web.WebView2.Core;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Automation.Peers;
using System.Text;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    const string TestOrigin = "https://test-session.invalid/";
    static void InvokeButton(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
    static void SetTestFlag(WebView source)
    {
        var manager = source.Profile.CookieManager;
        var flag = manager.CreateCookie("bili_ui_test", "local-example", "test-session.invalid", "/");
        flag.Expires = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds();
        flag.IsSecure = true;
        manager.AddOrUpdateCookie(flag);
    }
    static async Task<bool> HasTestFlag(WebView source)
    {
        // This only reads a synthetic value on a reserved test domain.
        var values = await source.Profile.CookieManager.GetCookiesAsync(TestOrigin);
        for (int i = 0; i < values.Count; i++)
            if (values[i].Name == "bili_ui_test" && values[i].Value == "local-example")
                return true;
        return false;
    }

    // The probe starts three different processes sharing only this scenario's
    // disposable data folder. No authenticated Bilibili session is ever used.
    async Task RestartAccountTest(string phase)
    {
        await Until(() => !checkingAccount, 24000);
        if (phase == "recover")
        {
            AssertQA(prefs.StartLocal && route == PageId.Later, "third process kept the local startup option");
            AssertQA(!HasProfile && account is { Profile: null } && !File.Exists(Path.Combine(AccountDirectory(), "session")), "startup finished clearing an abandoned sign-in");
            return;
        }
        if (phase == "restore")
        {
            AssertQA(prefs.StartLocal && HasProfile && viewer == null && !checkingAccount, "second process defers online validation on local startup");
            var (_, restored) = await PlaybackContext().OpenAsync(Handle, lifetime.Token);
            try
            {
                AssertQA(await HasTestFlag(restored.CoreWebView2), "selected WebView2 profile retained the test-domain flag across two application processes");
            }
            finally { restored.Close(); }
            var context = await ResolvePlaybackContextAsync(lifetime.Token);
            AssertQA(context.Guest && !HasProfile && account?.Profile == null, "a real unauthenticated response expires the restored marker before playback");
        }
        else if (phase == "prepare")
        {
            AssertQA(!HasProfile && account?.Profile == null, "first process starts with an empty account store");
            SetPreference(prefs with
            {
                StartLocal = true
            });
        }
        else
            throw new InvalidOperationException("Unknown restart test phase.");
        var profile = account!.Begin();
        var (_, controller) = await SignedContext(profile).OpenAsync(Handle, lifetime.Token);
        try
        {
            SetTestFlag(controller.CoreWebView2);
            AssertQA(await HasTestFlag(controller.CoreWebView2), "test-domain state stored in " + phase);
            await Task.Delay(600);
        }
        finally { controller.Close(); }
        if (phase == "prepare")
        {
            account.Commit(profile, new AccountStatus(LoginState.Verified, new Viewer(12345, "本机测试", "")));
            AssertQA(account.Active, "a selected profile is ready for a fresh process");
        }
        else
            AssertQA(account.NeedsCleanup && !HasProfile, "interrupted sign-in left in cleanup-only state for recovery");
    }

    async Task AccountIntegrationTest()
    {
        mutedForCheck = true;
        // Exercise the official web player's account isolation explicitly.
        SetPreference(prefs with
        {
            NativeVod = false,
            Brightness = Brightness.Light
        }, true);
        AssertQA(account != null && !HasProfile && viewer == null && loginWindow == null, "cold start remains a guest");
        InvokeButton(accountButton);
        await Until(() => loginWindow?.Rendered == true, 30000);
        var first = loginWindow!;
        await CheckScanSurface(first, "light first open from the main window");
        string original = account!.Profile!;
        AccountClick(accountButton);
        AssertQA(loginWindow == first && !HasProfile, "no duplicate sign-in or provisional authentication");
        first.Cancel();
        await Until(() => !checkingAccount, 18000);
        AssertQA(!HasProfile && account.Profile == null && loginWindow == null, "window cancellation leaves no active session");

        var item = new Item { Kind = MediaKind.Video, Id = "BV11pCEzHEA2", Title = "站内播放器回归视频" };
        db.Add(PageId.Later, item);
        OpenItem(item);
        await Until(() => shownStream || playerWork == null, 32000);
        var guestSource = web;
        AssertQA(web?.View?.Profile.IsInPrivateModeEnabled == true && web.ProfileName == null, "guest playback uses an InPrivate profile");
        InvokeButton(accountButton);
        await Until(() => loginWindow?.Rendered == true, 30000);
        var second = loginWindow!;
        await CheckScanSurface(second, "reopened during guest playback");
        var browser = second.CheckView!;
        var profile = account.Profile!;
        string profilePath = browser.Profile.ProfilePath;
        AssertQA(Directory.Exists(profilePath) && Path.GetFullPath(profilePath).StartsWith(account.BrowserRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "profile is confined to isolated test data");
        AssertQA(original != profile, "fresh profile on second sign-in");
        SetTestFlag(browser);
        AssertQA(await HasTestFlag(browser), "synthetic browser-state flag set only on reserved domain");

        // No real accounts or credentials are used. Feed a local fixture to the
        // application state machine after verifying the official page opened.
        var fixture = AccountStatus.Parse(Encoding.UTF8.GetBytes("""{"code":0,"data":{"isLogin":true,"mid":12345,"uname":"本机测试"}}"""));
        second.FinishForTest(fixture);
        await Until(() => !checkingAccount);
        AssertQA(HasProfile && viewer == fixture.User && loginWindow == null, "verified fixture activates account in shell");
        AssertQA(new AccountLedger(AccountDirectory()).Active, "verified profile selection survives ledger restart");
        AssertQA(web == guestSource && web?.Visible == true && !await HasTestFlag(web.View!), "sign-in leaves current guest playback isolated and uninterrupted");
        InvokeButton(accountButton);
        await Until(() => accountFlyout is { IsOpen: true, Content: FrameworkElement { IsLoaded: true, ActualWidth: > 0 } }, 4000);
        AssertQA(accountFlyout?.Content is FrameworkElement el && Descendant<TextBlock>(el, t => t.Text == "UID 12345") != null, "account flyout shows matching UID");
        var playAgain = Descendant<Button>(accountFlyout!.Content, b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b) == "用当前账号重新播放");
        AssertQA(playAgain is { IsLoaded: true, ActualWidth: > 0 } && !accountFlyout.ShouldConstrainToRootBounds, "account reload command is rendered in the windowed menu above the player");
        InvokeButton(playAgain ?? throw new Exception("Missing reload as current user"));
        await Until(() => web != guestSource, 5000);
        await Until(() => shownStream || playerWork == null, 32000);
        AssertQA(web?.View != null && web.ProfileName == profile && web.View.Profile.ProfileName == profile && !web.View.Profile.IsInPrivateModeEnabled, "player uses the sign-in profile");
        AssertQA(await HasTestFlag(web!.View!), "named profile preserved synthetic state across controllers");
        await Task.Delay(1700);
        LogTest("profile media " + await web.StateAsync() + " " + await web.View!.ExecuteScriptAsync("""
            [document.readyState, !!document.querySelector('.bpx-player-container'),document.querySelector('.bpx-player-container')?.dataset.screen,
             !!document.querySelector('.video-watchlater'),!!document.querySelector('.bpx-player-error-msg'),document.title.includes('出错'),document.visibilityState]
            """));
        const string isPrompt = """
            Array.from(document.querySelectorAll('.bili-mini-mask, .bili-mini-login, [role=dialog][aria-modal=true]'))
              .some(p=>p.getClientRects().length>0 && getComputedStyle(p).visibility!=='hidden')
            """;
        LogTest("provider prompt at startup " + await web.View.ExecuteScriptAsync(isPrompt));
        await Task.Delay(2600);
        bool blocked = await web.View.ExecuteScriptAsync(isPrompt) == "true";
        LogTest("provider prompt after startup " + blocked + " media " + await web.StateAsync());
        if (blocked && web.Paused)
        {
            AssertQA(!await web.PlayPauseAsync() && web.Paused, "playback controls respect the provider sign-in prompt");
        }
        else if (web.Paused)
        {
            AssertQA(playToggle?.IsEnabled == true, "manual play is reachable when automatic start is unavailable");
            InvokeButton(playToggle!);
        }
        await CheckMotion("profile-enabled official guest player");
        AssertQA(await web.View!.ExecuteScriptAsync("document.querySelector('.bpx-player-container')?.dataset.screen==='web'") == "true", "profile video is still fitted after player initialization");
        await CheckVideoPicture(this, screen!, "account playback");
        AssertQA(Descendant<Button>(captionArea!, b => AutomationProperties.GetName(b).Contains("账号稍后再看")) != null,
            "signed video provides an explicit account watch-later action");
        // Replace the one player control with an inert DOM fixture. Never
        // perform an actual account write, even in an isolated guest profile.
        var mockClick = await web.View!.ExecuteScriptAsync("""
            (() => {
              const action = document.querySelector('.video-watchlater .ops-watch-later');
              if (!action) return false;
              window.__testLater = 0;
              const fake = document.createElement('button');
              fake.className = 'ops-watch-later';
              fake.click = () => { window.__testLater++; };
              action.replaceWith(fake);
              return true;
            })()
            """);
        AssertQA(mockClick == "true", "official page exposes the watch-later control, replaced only for testing");
        int reads = 0;
        BrowserContext.LibraryFixture = url => !url.Contains("/toview/web") ? null : ++reads == 1 ?
            """{"code":0,"data":{"list":[]}}""" :
            $$$"""{"code":0,"data":{"list":[{"bvid":"{{{now!.Id}}}","title":"已经加入"}]}}""";
        InvokeButton(laterAction!);
        await Until(() => savedToAccount == true && !laterBusy, 18000);
        AssertQA(await web.View.ExecuteScriptAsync("window.__testLater") == "1" && db.Contains(PageId.Later, item), "account action reads back membership without toggling the local entry");
        InvokeButton(laterAction!);
        await Until(() => currentDialog != null);
        await Task.Delay(350);
        currentDialog!.Hide();
        await Until(() => !laterBusy);
        AssertQA(await web.View.ExecuteScriptAsync("window.__testLater") == "1", "cancelling removal never invokes a second site action");
        BrowserContext.LibraryFixture = null;
        var source = web;
        var ask = ConfirmLogoutAsync();
        await Until(() => currentDialog != null, 5000);
        await Task.Delay(400);
        currentDialog!.Hide();
        await ask;
        AssertQA(HasProfile && web == source && web.Visible, "cancelling logout keeps the active player");
        await CheckVideoPicture(this, screen!, "after dismissing the logout prompt");
        ToggleMini();
        await Task.Delay(470);
        AssertQA(miniMode && web?.View?.Profile.ProfileName == profile && mini!.IsTopmost, "pinned mini keeps the selected profile");
        Navigate(PageId.Settings);
        await Capture("fixture-settings");
        var signout = ConfirmLogoutAsync();
        await Until(() => currentDialog != null, 5000);
        await Task.Delay(450);
        var confirm = Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton" || b.Content as string == "退出登录");
        InvokeButton(confirm ?? throw new Exception("Sign-out confirmation is missing"));
        await signout;
        await Until(() => !checkingAccount, 22000);
        AssertQA(!HasProfile && account.Profile == null && viewer == null && mini == null && web == null, "logout closes signed-in mini and clears selected profile");
        AssertQA(db.Contains(PageId.Later, item), "logout preserves local watch-later records");
        var guest = PlaybackContext();
        AssertQA(guest.Guest, "further playback uses a separate private profile");
        // Profile.Delete is asynchronous and re-opening the same name while
        // pending deletion is invalid. Observe the original folder instead.
        await Until(() => !Directory.Exists(profilePath), 22000);
        AssertQA(!Directory.Exists(profilePath), "old profile and synthetic state removed from disk");

        // Restore a marker without an authenticated site session. The real
        // guest endpoint must revoke it, never turn the fixture into a login.
        var id = account.Begin();
        account.Commit(id, fixture);
        var resolved = await ResolvePlaybackContextAsync(lifetime.Token);
        AssertQA(resolved.Guest && !HasProfile && account.Profile == null, "expired session switches to guest before starting a new video");
    }
}
#endif
