#if BILI_QA
using System.Text.Json;
using Windows.Foundation;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task CheckLoginShutdown()
    {
        // Exercise cancellation while WebView2 starts, the native close
        // button while the form is ready, and closing both windows at once.
        foreach (var phase in new[] { "initialization", "native close", "shutdown" })
        {
            InvokeButton(accountButton);
            await Until(() => loginWindow != null);
            var login = loginWindow!;
            if (phase != "initialization")
                await Until(() => login.Rendered, 27000);
            if (phase == "shutdown")
            {
                AssertQA(loginWindow == login && checkingAccount && !HasProfile, "waiting for a scan when the main window closes");
                // RunTestsAsync now calls the same StopAsync as the shell.
                return;
            }
            if (phase == "initialization")
                login.Cancel();
            else
                WindowChecks.RequestClose(login);
            await Until(() => !checkingAccount, 25000);
            AssertQA(loginWindow == null && account is { Profile: null } && !HasProfile, "no active session left after " + phase);
        }
    }

    // Only public element geometry is queried on a fresh, empty profile. Check
    // the actual composited window independently. Do not read a challenge URL,
    // decode a QR code, or store an image of the login page.
    async Task CheckScanSurface(SignInWindow screen, string label)
    {
        const string geometry = """
            (() => {
              const el=[...document.querySelectorAll('.login-scan__qrcode img, .login-scan__qrcode canvas')].find(el=>el.getBoundingClientRect().width>=95 && (el.tagName!=='IMG' || el.complete&&el.naturalWidth>0));
              if(!el) return [];
              const box=el.getBoundingClientRect();
              if(box.width<95 || Math.abs(box.width-box.height)>2 || box.left<0 || box.top<0 ||
                 box.right>innerWidth || box.bottom>innerHeight) return [];
              return [box.left/innerWidth,box.top/innerHeight,box.width/innerWidth,box.height/innerHeight];
            })()
            """;
        WindowChecks.Sample pixels = default;
        bool measured = false;
        for (int i = 0; i < 28; i++)
        {
            await Task.Delay(300);
            if (!screen.Rendered || screen.CheckView is not { } page || !AccountStatus.IsPassport(page.Source))
                continue;
            var coords = JsonSerializer.Deserialize<double[]>(await page.ExecuteScriptAsync(geometry));
            if (coords is not { Length: 4 })
                continue;
            var element = screen.WebElement;
            var area = new Rect(coords[0] * element.ActualWidth, coords[1] * element.ActualHeight, coords[2] * element.ActualWidth, coords[3] * element.ActualHeight);
            pixels = await WindowChecks.Read(screen, element, area);
            measured = true;
            if (pixels.Pattern)
                break;
        }
        LogTest($"QR window sample {label}: {pixels}");
        if (!measured && screen.CheckView is { } current)
            LogTest("Geometry diagnostics " + await current.ExecuteScriptAsync("[innerWidth,innerHeight,[...document.querySelectorAll('.login-scan__qrcode img,.login-scan__qrcode canvas')].map(el=>[el.tagName,el.offsetWidth,el.offsetHeight,el.naturalWidth||0,el.complete])]"));
        AssertQA(measured && pixels.Pattern, "visible high-contrast scan pattern in the actual window " + label);
    }

    async Task PassportTest()
    {
        File.WriteAllText(Path.Combine(ResultDir, "samples.csv"), "phase,sample,processes,cpu_pct,private_ws_mib,ws_mib,private_commit_mib\n");
        await Measure("GuestHome", 5);
        AssertQA(!Directory.Exists(AccountDirectory()) && sampledProcesses.Count == 1, "no WebView profile created for guest browsing");
        SetPreference(prefs with
        {
            Brightness = Brightness.Dark,
            Palette = "iris"
        }, true);
        var ledger = new AccountLedger(Path.Combine(db.Root, "Verification"));
        string profile = ledger.Begin();
        var account = new BrowserContext(ledger.BrowserRoot, profile);
        var screen = new SignInWindow(account, AppWindow.Id);
        try
        {
            screen.ShowLogin();
            await Until(() => screen.Rendered, 27000);
            var page = screen.CheckView!;
            AssertQA(AccountStatus.IsPassport(page.Source) && !page.Profile.IsInPrivateModeEnabled && page.Profile.ProfileName == profile, "HTTPS official login in isolated named profile");
            AssertQA(!page.Settings.IsPasswordAutosaveEnabled && !page.Settings.IsGeneralAutofillEnabled && !page.Settings.IsWebMessageEnabled && !page.Settings.AreHostObjectsAllowed, "password autofill, web bridge and native host objects disabled");
            await CheckScanSurface(screen, "dark first open without resize");
            foreach (var process in page.Environment.GetProcessInfos())
                sampledProcesses.Add((int)process.ProcessId);
            await Measure("Passport", 5, true);
            AssertQA(Snapshot(true).Count > 1, "WebView2 processes included during sign-in");
            InvokeButton(screen.CheckButton);
            await Until(() => screen.VerificationsForTest > 0 && !screen.CheckInProgress, 18000);
            AssertQA(!screen.Completion.IsCompleted && screen.HintText.Contains("尚未登录"), "actual guest status cannot activate an account");
            await CheckScanSurface(screen, "after guest check without resize");
            int attempt = screen.Attempt;
            InvokeButton(screen.RefreshButton);
            await Until(() => screen.Attempt > attempt && screen.Rendered, 27000);
            await CheckScanSurface(screen, "after refreshing the login page");
            var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(screen)) / 96d;
            screen.AppWindow.Resize(new SizeInt32((int)(665 * dpi), (int)(550 * dpi)));
            await Task.Delay(600);
            await CheckScanSurface(screen, "compact 665x550");
            if (screen.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
                await Task.Delay(750);
                await CheckScanSurface(screen, "maximized");
                presenter.Restore();
                await Task.Delay(500);
                await CheckScanSurface(screen, "restored");
            }
            screen.TriggerReturnForTest();
            await Until(() => screen.VerificationsForTest > 1, 5500);
            await Until(() => !screen.CheckInProgress, 15000);
            AssertQA(!screen.Completion.IsCompleted && screen.HintText.Contains("尚未登录"), "return navigation triggers verification but never grants sign-in by itself");
        }
        finally
        {
            screen.Cancel();
            await screen.Completion;
            await account.ClearAsync(Handle);
            ledger.Erased(profile);
        }
        AssertQA(new AccountLedger(ledger.DirectoryPath).Profile == null, "cancel clears draft and profile");
        await Until(() => Snapshot(true).Count == 1, 20000);
        await Measure("AfterCancel", 5, true);
        AssertQA(Snapshot(true).Count == 1, "sign-in browser processes have exited after cancellation");
    }
}
#endif
