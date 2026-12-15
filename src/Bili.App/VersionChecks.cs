#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task VersionChecks(string scenario)
    {
        if (scenario == "autonext")
        {
            var h = await FixtureStart();
            await CheckMotion("prepare");
            memorySample.Stop();
            ApplyBudget(false);
            AssertQA(nextTarget == null, "no early preparation");
            await h.SeekAsync(13);
            await Until(() => nextDetails?.Page == 2);
            AssertQA(now?.Page == 1 && db.Watched(FixtureVideo.AtPage(2)) == 0 && web == h, "next metadata does not start playback or record history");
            ApplyBudget(true);
            AssertQA(nextTarget == null, "memory pressure cancels preparation");
            ApplyBudget(false);
            SetPreference(prefs with { AutoParts = false });
            ConsiderNext();
            AssertQA(nextTarget == null, "auto parts disabled");
            QueueVideo(FixtureVideo.AtPage(2), false);
            ConsiderNext();
            AssertQA(nextDetails?.Page == 2 && playQueue.Count == 1, "manual queue takes priority");
            var alternate = FixtureVideo with { Id = "BV11pCEzHEA3" };
            QueueVideo(alternate, true);
            ConsiderNext();
            await Until(() => nextDetails?.Id == alternate.Id);
            AssertQA(web == h && !db.Contains(PageId.History, alternate), "public lookup leaves current page and history untouched");
            playQueue.Remove(alternate);
            UpdateQueueEntry();
            ConsiderNext();
            var local = Item.Local(SamplePath);
            QueueVideo(local, true);
            AssertQA(nextDetails == null, "reordering drops stale metadata");
            playQueue.Remove(local);
            UpdateQueueEntry();
            SetPreference(prefs with { PrepareNext = false });
            ConsiderNext();
            AssertQA(nextTarget == null, "preparation switch independent of queue");
            SetPreference(prefs with { PrepareNext = true });
            ConsiderNext();
            ToggleFullScreen();
            await h.SeekAsync(19.45);
            await Until(() => shownStream && now?.Page == 2);
            AssertQA(IsPlayerFullScreen && usedNextDetails && playQueue.Count == 0, "end consumes matching metadata once and keeps fullscreen");
            EndPlayback();

            cache.Add(FixtureVideo, SamplePath, true);
            await Until(() => cache.Find(FixtureVideo) != null);
            var cachedPath = cache.PathOf(cache.Find(FixtureVideo)!);
            QueueVideo(FixtureVideo, false);
            var second = await FixtureStart(2);
            await CheckMotion("offline next");
            SetPreference(prefs with { Performance = PerformanceMode.Economy });
            await second.SeekAsync(13);
            await Until(() => second.Position >= 12);
            ConsiderNext();
            AssertQA(nextTarget == null, "economy skips preparation");
            SetPreference(prefs with { Performance = PerformanceMode.Balanced });
            await Until(() => nextTarget != null);
            bool readOnly = false;
            try { using var file = File.Open(cachedPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
            catch (IOException) { readOnly = true; }
            AssertQA(readOnly && nextDetails == null, "offline queue holds read-only verified file");
            await second.SeekAsync(19.45);
            await Until(() => shownStream && media != null);
            AssertQA(playingFromCache && !usedNextDetails && playQueue.Count == 0, "queued offline copy uses native playback");
            EndPlayback();
            return;
        }
        var dialog = EditShortcuts();
        await Until(() => currentDialog?.IsLoaded == true);
        await Capture("keys", currentDialog);
        var mute = Descendant<ComboBox>(currentDialog!, c => AutomationProperties.GetName(c) == "静音");
        AssertQA(mute != null && mute.SelectedItem as string == "M", "settings list default mute key");
        mute!.SelectedItem = "D";
        var comments = Descendant<ComboBox>(currentDialog!, c => AutomationProperties.GetName(c) == "弹幕");
        AssertQA(comments?.SelectedItem as string == "M", "collision immediately swaps dropdowns");
        var reset = Descendant<Button>(currentDialog!, b => AutomationProperties.GetName(b) == "恢复默认");
        InvokeButton(reset!);
        await Until(() => mute.SelectedItem as string == "M");
        AssertQA(comments?.SelectedItem as string == "D", "reset keeps default shortcuts");
        mute.SelectedItem = "K";
        currentDialog!.Hide();
        await dialog;
        AssertQA(KeyFor(VirtualKey.M) == "M", "cancel discards draft");
        dialog = EditShortcuts();
        await Until(() => currentDialog?.IsLoaded == true);
        await Task.Delay(350);
        mute = Descendant<ComboBox>(currentDialog!, c => AutomationProperties.GetName(c) == "静音");
        mute!.SelectedItem = "K";
        var stepPicker = Descendant<ComboBox>(currentDialog!, c => AutomationProperties.GetName(c) == "快进和快退时长");
        stepPicker!.SelectedIndex = 1;
        var primary = Descendant<Button>(currentDialog!, b => b.Content as string == "保存");
        InvokeButton(primary!);
        await dialog;
        AssertQA(KeyFor(VirtualKey.M) == "K" && PlaybackKeys.Resolve(db.LoadPreferences().ShortcutKeys, 'K') == 'M', "custom mapping saved");
        var h2 = await FixtureStart();
        await CheckMotion("keyboard");
        AssertQA(!PlaybackShortcut(VirtualKey.M, false) && !PlaybackShortcut(VirtualKey.K, true), "old binding and repeated mute suppressed");
        AssertQA(AutomationProperties.GetName(deck!.Sound).EndsWith("K", StringComparison.Ordinal), "remapped tooltip");
        PlaybackShortcut(VirtualKey.I, false);
        await Until(() => prefs.Speed == 1.25);
        PlaybackShortcut(VirtualKey.U, false);
        await Until(() => prefs.Speed == 1);
        BeginSpace();
        EndSpace();
        await Until(() => h2.Paused);
        double start = h2.Position;
        PlaybackShortcut(VirtualKey.Right, false);
        await Until(() => h2.Position >= start + 9.8);
        AssertQA(h2.Paused && Math.Abs(h2.Position - start - 10) < .3, "custom ten-second step keeps pause");
        ToggleMini();
        AssertQA(miniMode && mini!.PlayerKey!(VirtualKey.N, false), "next from floating player");
        await Until(() => now?.Page == 2 && shownStream);
        RestoreMain();
        OpenItem(Item.Local(SamplePath));
        await Until(() => shownStream && media != null);
        var native = media!;
        native.IsMuted = false;
        native.Volume = .55;
        PlaybackShortcut(VirtualKey.Up, false);
        AssertQA(Math.Abs(native.Volume - .60) < .01, "volume key increments five percent");
        PlaybackShortcut(VirtualKey.K, false);
        AssertQA(native.IsMuted, "custom mute controls native player");
        EndPlayback();
    }
}
#endif
