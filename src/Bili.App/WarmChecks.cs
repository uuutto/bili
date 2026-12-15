#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    internal Microsoft.Web.WebView2.Core.CoreWebView2Controller? ControllerForTest => controller;
}

internal sealed partial class Shell
{
    int StandbySnapshot(string stage)
    {
        if (standby.PreparedView is { } prepared)
        {
            var processes = prepared.Environment.GetProcessInfos();
            for (int i = 0; i < processes.Count; i++)
                sampledProcesses.Add((int)processes[i].ProcessId);
        }
        var readings = Snapshot(true);
        LogTest($"Idle resources {stage} processes={readings.Count} private={readings.Values.Sum(x => x.Private) / 1048576d:F1} MiB");
        return readings.Count;
    }
    async Task WarmChecks()
    {
        lowHeadroom = false;
        AssertQA(!standby.Occupied && PlayerRetention.TotalSeconds == 8, "no standby at startup, balanced holds for eight seconds");
        TrackOnlineStart();
        TrackOnlineStart();
        AssertQA(PlayerRetention.TotalSeconds == 22, "rapid switches extend retention");
        lowHeadroom = true;
        AssertQA(PlayerRetention.TotalSeconds == 5, "reduced headroom shortens retention");
        lowHeadroom = false;
        DropStandby();
        StandbySnapshot("before hover");
        foreground = false;
        ConsiderPlayer(pageHost, FixtureVideo);
        AssertQA(hoverIntent?.IsEnabled != true, "no preheat in background");
        foreground = true;
        lastPass = Environment.TickCount64;
        ConsiderPlayer(pageHost, FixtureVideo);
        AssertQA(hoverIntent!.Interval.TotalMilliseconds > 350, "passing multiple cards waits longer");
        CancelIntent(pageHost);
        await Task.Delay(430);
        AssertQA(!standby.Occupied, "passing over cards does not create players");
        ConsiderPlayer(pageHost, FixtureVideo);
        await Until(() => standby.PreparedView != null, 6000);
        var prepared = standby.PreparedView!;
        AssertQA(prepared.Source is "" or "about:blank" && prepared.IsMuted && web == null && now == null &&
            !db.Contains(PageId.History, FixtureVideo), "preheat never requests a page or records history");
        StandbySnapshot("blank preheat");
        // With no completed hover, a short press must still overlap controller
        // creation with the interval before the button raises Click.
        await standby.DrainAsync();
        ConsiderPlayer(pageHost, FixtureVideo, pressed: true);
        AssertQA(standby.Occupied && hoverIntent?.IsEnabled != true && web == null && now == null,
            "a quick press begins only blank preparation without waiting for hover");
        await Until(() => standby.PreparedView != null, 6000);
        AssertQA(standby.PreparedView!.Source is "" or "about:blank" && standby.PreparedView.IsMuted &&
            !db.Contains(PageId.History, FixtureVideo), "a canceled press cannot load the site or start history");
        var firstController = standby.ControllerForTest;
        mutedForCheck = true;
        openTimer = System.Diagnostics.Stopwatch.StartNew();
        OpenItem(new Item { Kind = MediaKind.Video, Id = "av90210", Title = "短按起播" });
        await Until(() => shownStream && web is { Visible: true, SoundReady: true, Duration: > 5 }, 12000);
        openTimer.Stop();
        var first = web!;
        int navigate = openingStages.IndexOf("navigation requested");
        AssertQA(now?.Id == FixtureVideo.Id && navigate >= 0 && navigate < openingStages.IndexOf("updating details"),
            "canonical video starts loading before resolved details are laid out");
        AssertQA(firstController != null && ReferenceEquals(first.ControllerForTest, firstController) && !standby.Occupied,
            "pressed controller claimed once on click");
        await CheckMotion("initial playback");
        await first.ProbePlayer("window.__priorPlayback = true");
        EndPlayback();
        AssertQA(standby.Occupied, "only the detached controller is retained");
        SetPreference(prefs with { Speed = 1.5 });
        var second = await FixtureStart(2);
        AssertQA(first.View == null && first != second && ReferenceEquals(second.ControllerForTest, firstController),
            "same-profile replay reuses the controller and detaches the old host");
        AssertQA(await second.ProbePlayer("window.__priorPlayback === undefined") == "true" && now?.Page == 2,
            "previous document and part are gone");
        AssertQA(await FixtureRead(second, "playbackRate") == 1.5, "new playback settings, not old injected script");
        await CheckMotion("reused player");
        await second.SetLevelAsync(38);
        await Until(() => second.Level == 38);
        ToggleMini();
        await Task.Delay(410);
        var third = await FixtureStart(1);
        AssertQA(ReferenceEquals(third.ControllerForTest, firstController) && second.View == null && third.MediaRevision == 1, "new part in a fresh media session after PiP");
        EndPlayback();
        await Until(() => standby.PreparedView != null, 3000);
        AssertQA(standby.PreparedView!.Source == "about:blank" && standby.PreparedView.IsMuted, "retained controller is blank and muted");
        await Task.Delay(2400);
        AssertQA(standby.PreparedView!.MemoryUsageTargetLevel.ToString() == "Low", "idle standby lowers its memory target");
        var other = FixtureVideo with { Id = "BV1xx411c7mD", Title = "切换测试" };
        OpenItem(other);
        await Until(() => shownStream && web?.SoundReady == true, 7000);
        AssertQA(ReferenceEquals(web!.ControllerForTest, firstController) && web.View!.Source.Contains(other.Id, StringComparison.Ordinal) &&
            web.View.MemoryUsageTargetLevel.ToString() == "Normal" && web.MediaRevision == 1,
            "another BV restores normal priority on the original controller");
        await web.ProbePlayer("window.__testGeneration = 'departing'");
        OpenItem(FixtureVideo);
        OpenItem(other);
        OpenItem(FixtureVideo.AtPage(2));
        await Until(() => web?.SoundReady == true && shownStream && now?.Page == 2, 8500);
        AssertQA(await web!.ProbePlayer("window.__testGeneration === undefined") == "true" && now!.Id == FixtureVideo.Id,
            "during rapid replacement only the last requested document survives");
        await CheckMotion("after rapid switch");
        EndPlayback();
        SetPreference(prefs with { Performance = PerformanceMode.Economy });
        ConsiderPlayer(pageHost, FixtureVideo);
        ConsiderPlayer(pageHost, FixtureVideo, pressed: true);
        await Task.Delay(450);
        AssertQA(!standby.Occupied && hoverIntent?.IsEnabled != true, "economy releases and skips preheating");
        var cold = await FixtureStart();
        AssertQA(!ReferenceEquals(cold.ControllerForTest, firstController), "economy starts independently");
        EndPlayback();
        AssertQA(!standby.Occupied, "no retention in economy");
        SetPreference(prefs with { Performance = PerformanceMode.Smooth });
        ConsiderPlayer(pageHost, FixtureVideo);
        await Until(() => standby.PreparedView != null, 6000);
        AssertQA(PlayerRetention.TotalSeconds is 10 or 5, "smooth starts with short retention");
        standby.LimitIdle(3);
        AssertQA(standby.SecondsLeft <= 3, "running slot is shortened without rebuilding");
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.Minimize();
        await Until(() => !standby.Occupied, 3000);
        presenter.Restore();
        await Task.Delay(350);
        AssertQA(!standby.Occupied, "minimizing drops the blank controller");
        SetPreference(prefs with { Performance = PerformanceMode.Balanced });
        foreground = true;
        var signed = account!.Begin();
        var viewerTest = new Viewer(54321, "预热测试", "");
        account.Commit(signed, new AccountStatus(LoginState.Verified, viewerTest));
        AcceptViewer(viewerTest);
        ConsiderPlayer(pageHost, FixtureVideo);
        await Until(() => standby.PreparedView != null, 6000);
        AssertQA(standby.PreparedView!.Profile.ProfileName == signed, "preheat belongs to the active profile");
        ExpirePersonalLists("测试会话过期");
        ConsiderPlayer(pageHost, FixtureVideo);
        AssertQA(!standby.Occupied && hoverIntent?.IsEnabled != true, "unverified profile drops and cannot start standby");
        AcceptViewer(viewerTest);
        ConsiderPlayer(pageHost, FixtureVideo);
        await Until(() => standby.PreparedView != null, 6000);
        var signedController = standby.ControllerForTest;
        await ClearProfileAsync();
        AssertQA(!standby.Occupied && !HasProfile, "logout drains standby before clearing the profile");
        var guest = await FixtureStart();
        AssertQA(!ReferenceEquals(guest.ControllerForTest, signedController) && guest.ProfileName == null, "no profile reuse across sign out");
        EndPlayback();
        await Until(() => standby.PreparedView != null, 3000);
        await Task.Delay(3100);
        StandbySnapshot("retained blank after playback");
        await Until(() => !standby.Occupied, 17500);
        await Task.Delay(3000);
        AssertQA(StandbySnapshot("expired") == 1, "no standby browser processes left after expiry");
        AssertQA(web == null && now == null, "balanced expires with no active site or player");
    }
}
#endif
