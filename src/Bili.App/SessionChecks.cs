#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task ReopenChecks()
    {
        prefs = prefs with { StoreHistory = false, ResumePlayback = false };
        await FixtureStart();
        await CheckMotion("guest without history");
        ToggleMini();
        await Task.Delay(300);
        OpenItem(FixtureVideo, 6);
        await Until(() => web is { Visible: true, Duration: > 0 } && shownStream);
        bool link = web!.View!.Source.Contains("t=6", StringComparison.Ordinal);
        LogTest($"Explicit time opened {link} in main={!miniMode}");
        var before = web;
        if (!before.Paused)
            await before.PlayPauseAsync();
        await before.SeekAsync(8.35);
        await Until(() => before.Position is >= 8 and < 9 && before.Paused);
        if (!miniMode)
            ToggleMini();
        var floating = mini;
        var name = account!.Begin();
        var test = new Viewer(12345, "本机测试", "");
        account.Commit(name, new AccountStatus(LoginState.Verified, test));
        AcceptViewer(test);
        RefreshBadge();
        InvokeButton(accountButton);
        await Until(() => accountFlyout is { IsOpen: true, Content: FrameworkElement { IsLoaded: true, ActualWidth: > 0 } });
        var reload = Descendant<Button>(accountFlyout!.Content, b => AutomationProperties.GetName(b) == "用当前账号重新播放");
        AssertQA(reload != null, "account replay is available during floating guest playback");
        InvokeButton(reload!);
        await Until(() => web != before && shownStream && web?.Visible == true, 16000);
        bool stayed = miniMode && floating == mini;
        bool position = web!.View!.Source.Contains("t=8", StringComparison.Ordinal);
        bool replaced = before.View == null && web.ProfileName == name;
        LogTest($"Account replay in same mini={stayed}, retained time={position}, replaced controller={replaced}");
        EndPlayback();
        await ClearProfileAsync();
        AssertQA(link, "opening an explicit timestamp in a floating video honors it");
        AssertQA(position && stayed && replaced, "replaying as the current account retains mini and paused time with history disabled");
        AssertQA(!db.Contains(PageId.History, FixtureVideo), "reopening does not depend on a hidden history write");
    }

    async Task DialogEndChecks()
    {
        var host = await FixtureStart();
        await CheckMotion("before queue dialog");
        var queued = Item.Local(SamplePath);
        QueueVideo(queued, false);
        await host.SeekAsync(18.5);
        await Until(() => host.Position > 18);
        var dialog = ShowQueue();
        await Until(() => currentDialog?.IsLoaded == true && !host.Visible);
        // Hidden muted video is paused on some machines. Finish the sample
        // and deliver the same in-flight completion message deterministically.
        await host.ProbePlayer("document.querySelector('video').currentTime=document.querySelector('video').duration");
        await Task.Delay(350);
        if (!endPending)
        {
            LogTest("Simulating in-flight part-ended after hiding a muted controller");
            await host.ProbePlayer("window.chrome.webview.postMessage('part-ended')");
            await Task.Delay(430);
        }
        string? ended = await host.ProbePlayer("document.querySelector('video').ended");
        LogTest($"Hidden while editing, ended={ended} pending={endPending} complete={completed}");
        bool waiting = endPending && completed && web == host;
        currentDialog!.Hide();
        await dialog;
        AssertQA(ended == "true" && waiting, "a presented video can finish once underneath a queue dialog");
        await Until(() => media != null && shownStream && now == queued);
        AssertQA(host.View == null && playQueue.Count == 0 && media != null, "dismissing the queue advances once");
        EndPlayback();

        // In the floating window the media stays visible. Exercise an actual
        // ending and verify that the user's choice beats the deferred advance.
        var floating = await FixtureStart();
        await CheckMotion("before manual choice");
        ToggleMini();
        await Task.Delay(330);
        QueueVideo(queued, false);
        var choice = FixtureVideo.AtPage(2);
        QueueVideo(choice, false);
        var selection = ShowQueue();
        await Until(() => currentDialog?.IsLoaded == true && floating.Visible);
        var list = Descendant<ListView>(currentDialog!, v => v.CanReorderItems)!;
        list.SelectedIndex = 1;
        await floating.SeekAsync(19.1);
        await Until(() => endPending && completed, 5000);
        AssertQA(web == floating && playQueue.Count == 2 && await floating.ProbePlayer("document.querySelector('video').ended") == "true",
            "real completion in a floating video waits for queue editing");
        int before = generation;
        var confirm = Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton" || b.Content as string == "播放选中项");
        InvokeButton(confirm ?? throw new Exception("Missing queue selection button"));
        await selection;
        await Until(() => web != floating && shownStream && now?.Page == 2, 8000);
        AssertQA(miniMode && generation == before + 2 && playQueue.Count == 1 && playQueue.Items[0] == queued,
            "explicit dialog selection has priority and opens only one renderer");
        EndPlayback();
        playQueue.Clear();
    }

    async Task FocusLossChecks()
    {
        prefs = prefs with { Speed = 1.25 };
        var host = await FixtureStart();
        await CheckMotion("before focus transfer");
        ToggleMini();
        await Task.Delay(430);
        WindowActivated(WindowActivationState.CodeActivated);
        BeginSpace();
        await Until(() => holdActive);
        await Task.Delay(210);
        AssertQA(await FixtureRead(host, "playbackRate") == 2, "temporary rate active in mini");
        WindowActivated(WindowActivationState.Deactivated);
        await Task.Delay(310);
        bool mainReleased = !holdActive && !spacePressed && await FixtureRead(host, "playbackRate") == 1.25;
        CancelSpace();
        RestoreMain();
        await Task.Delay(460);
        BeginSpace();
        await Until(() => holdActive);
        await Task.Delay(170);
        var editor = await host.ProbePlayer("""
            (()=>{ const input=document.body.appendChild(document.createElement('input'));
              let received=false;
              input.addEventListener('focusin',()=>{received=true},{once:true});
              input.focus();
              const real=received;
              if (!real) input.dispatchEvent(new FocusEvent('focusin',{bubbles:true}));
              return [real,received,document.activeElement===input];})()
            """);
        LogTest($"Site editor [native focus, focusin delivered, active] {editor}");
        await Task.Delay(430);
        LogTest($"Editor active hold={holdActive} pressed={spacePressed} rate={await FixtureRead(host, "playbackRate")} paused={host.Paused}");
        bool editReleased = !holdActive && !spacePressed && await FixtureRead(host, "playbackRate") == 1.25;
        LogTest($"Released on deactivation while floating={mainReleased}, editing in player={editReleased}");
        AssertQA(mainReleased, "deactivation of main window during mini playback cancels space");
        AssertQA(editReleased && !host.Paused, "entering a site editor cancels space without pausing");
        EndPlayback();
    }
}
#endif
