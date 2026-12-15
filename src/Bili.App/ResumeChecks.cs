#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task ResumeChecks(string phase)
    {
        LogTest("Resume step " + phase);
        mutedForCheck = true;
        var file = Item.Local(SamplePath, "晨湖 · 无声短片") with { Duration = 20 };
        var part = FixtureVideo.AtPage(2);
        if (phase == "prepare")
        {
            AssertQA(!prefs.RememberQueue && continueHost?.Child == null, "empty history does not occupy space");
            QueueVideo(FixtureVideo, false);
            AssertQA(db.LoadQueue().Count == 0, "default queue stays in memory");
            Navigate(PageId.Settings);
            await Task.Delay(400);
            var remember = Descendant<ToggleSwitch>(pageHost, t => AutomationProperties.GetName(t) == "记住播放队列");
            AssertQA(remember != null, "queue preference is reachable");
            remember!.IsOn = true;
            QueueVideo(file, true);
            AssertQA(db.LoadQueue().Select(i => i.PartKey).SequenceEqual([file.PartKey, FixtureVideo.PartKey]), "enabling saves existing queue and insert next");
            db.Add(PageId.History, file);
            db.SavePosition(file, 6);
            db.Add(PageId.History, part);
            db.SavePosition(part, 8);
            return;
        }
        if (phase == "recover")
        {
            AssertQA(!prefs.RememberQueue && playQueue.Count == 0 && db.LoadQueue().Count == 0, "disabled queue remains empty on third start");
            AssertQA(continueHost?.Child == null && db.ResumeItems().Count == 0, "clearing history removes continue entries after restart");
            return;
        }

        AssertQA(prefs.RememberQueue && playQueue.Count == 2 && playQueue.Items[0].PartKey == file.PartKey && now == null, "second process restores ordered queue without autoplay");
        await Until(() => continuePlay?.IsLoaded == true);
        AssertQA(AutomationProperties.GetName(continuePlay!).Contains("00:08") && continuePlay!.ActualWidth > 220, "latest resume entry shows exact time");
        await Capture("continue", continueHost);
        await Capture("discovery");
        InvokeButton(continueMore!);
        await Until(() => currentDialog?.IsLoaded == true);
        await Capture("recent", currentDialog);
        var choices = Descendant<ListView>(currentDialog!, v => v.Items.Count == 2);
        AssertQA(choices != null && choices.SelectedIndex == 0, "resume picker lists only incomplete videos");
        currentDialog!.Hide();
        await Until(() => !modal);
        var originalSize = AppWindow.Size;
        AppWindow.Resize(new SizeInt32((int)(570 * Scale), (int)(490 * Scale)));
        SetPreference(prefs with { Brightness = Brightness.Dark, Palette = "iris" }, true);
        await Capture("continue-narrow", continueHost);
        AssertQA(continuePlay!.ActualWidth > 180 && continueMore!.ActualWidth > 30 &&
            continuePlay.ActualWidth + continueMore.ActualWidth <= continueHost!.ActualWidth, "compact layout keeps both actions visible");
        AppWindow.Resize(originalSize);
        await Capture("continue-dark", continueHost);
        List.Query = "test";
        RenderTopics();
        AssertQA(continueHost!.Child == null, "search results hide continue strip");
        List.Query = "";
        RenderTopics();
        await Until(() => continuePlay?.IsLoaded == true);
        InvokeButton(continuePlay!);
        await Until(() => shownStream && web?.Visible == true && watching);
        AssertQA(now?.PartKey == part.PartKey && startAt == 8 && web!.Position >= 7.8, "continue opens exact part and time");
        ToggleMini();
        AssertQA(continueHost?.Child == null, "no stale resume action during floating playback");
        RestoreMain();
        EndPlayback();
        await Until(() => continueMore?.IsLoaded == true);
        InvokeButton(continueMore!);
        await Until(() => currentDialog?.IsLoaded == true);
        await Task.Delay(360);
        var picker = Descendant<ListView>(currentDialog!, v => v.Items.Count == 2)!;
        picker.SelectedIndex = 1;
        var confirm = Descendant<Button>(currentDialog!, b => b.Name == "PrimaryButton" || b.Content as string == "继续播放");
        InvokeButton(confirm!);
        await Until(() => shownStream && media != null && watching);
        AssertQA(startAt == 6 && media!.PlaybackSession.Position.TotalSeconds >= 5.9, "local resume uses exact position");
        AssertQA(playQueue.Count == 1 && db.LoadQueue().Single().PartKey == FixtureVideo.PartKey, "consumed item is removed from saved queue");
        EndPlayback();
        db.Finish(part);
        SetPreference(prefs with { ShowContinue = false });
        Navigate(PageId.Home);
        AssertQA(continueHost?.Child == null && db.ResumeItems().Count == 1, "hiding continue leaves local history intact");
        SetPreference(prefs with { ShowContinue = true, StoreHistory = false });
        Navigate(PageId.Home);
        AssertQA(continueHost?.Child == null, "history disabled hides continue");
        SetPreference(prefs with { StoreHistory = true, ResumePlayback = false });
        Navigate(PageId.Home);
        AssertQA(continueHost?.Child == null, "resume disabled hides continue");
        SetPreference(prefs with { ResumePlayback = true, RememberQueue = false });
        AssertQA(playQueue.Count == 1 && db.LoadQueue().Count == 0, "opt-out deletes persisted queue but preserves session");
        db.Clear(PageId.History);
    }
}
#endif
