#if BILI_QA
namespace Bili.Desktop;

internal sealed partial class Shell
{
    async Task ActionChecks(string scenario)
    {
        mutedForCheck = true;
        if (scenario == "action-site")
        {
            OpenItem(new Item { Kind = MediaKind.Video, Id = FixtureVideo.Id, Title = "操作布局" });
            await Until(() => web?.Visible == true && shownStream, 25000);
            await Task.Delay(1800);
            var controls = await web!.ProbePlayer("""
                Array.from(document.querySelectorAll('.video-toolbar-left>*,.video-toolbar-left [class*="video-"],.video-toolbar-left [class*="toolbar-"]')).slice(0,32).map(n=>[n.tagName,n.className.toString().slice(0,80)])
                """);
            LogTest("Public toolbar " + controls);
            AssertQA(controls != null && new[] {"video-like ", "video-coin ", "video-fav "}.All(name => controls.Contains(name, StringComparison.Ordinal)),
                "like coin and favorite are present on the public page");
            await RevealChecks();
            deck!.KeepOpen = true;
            await Capture("site-bar", CurrentControls);
            await Capture("site-row", watchDetails!.Actions);
            AppWindow.Resize(new SizeInt32((int)(570 * Scale), (int)(650 * Scale)));
            await Task.Delay(650);
            var scroll = (ScrollViewer)Descendant<ScrollViewer>(captionArea!, s => ReferenceEquals(s.Content, watchDetails!.Actions))!;
            AssertQA(scroll.ScrollableWidth < 1, "actions fit narrow window without scrolling");
            await Capture("narrow-actions", watchDetails.Actions);
            EndPlayback();
            return;
        }
        if (scenario == "actions")
        {
            var profile = account!.Begin();
            var user = new Viewer(54321, "交互测试", "");
            account.Commit(profile, new AccountStatus(LoginState.Verified, user));
            AcceptViewer(user);
        }
        var active = await FixtureStart();
        await RevealChecks();
        deck!.KeepOpen = true;
        if (scenario == "barlayout")
        {
            Button? FindBar(string title) => Descendant<Button>(deck!.Root,
                b => AutomationProperties.GetName(b).StartsWith(title, StringComparison.Ordinal));
            var focus = FindBar("专注");
            var miniButton = FindBar("小窗");
            AssertQA(focus != null && miniButton != null, "focus and mini are in the bottom player bar");
            var group = (StackPanel)deck.Full.Parent;
            var index = group.Children.IndexOf(deck.Full);
            AssertQA(group.Children[index-1] == miniButton && group.Children[index-2] == focus,
                "focus mini fullscreen are adjacent in order");
            AssertQA(Descendant<Button>(watchTools!, b=>AutomationProperties.GetName(b).Contains("专注") ||
                AutomationProperties.GetName(b).Contains("小窗")) == null, "old top actions are gone");
            await Capture("bar", CurrentControls);
            InvokeButton(focus!);
            await Until(() => theater && deck != null);
            await RevealChecks();
            AssertQA(web == active && FindBar("退出专注") != null, "focused player keeps original surface");
            InvokeButton(FindBar("退出专注")!);
            await Until(() => !theater && deck != null);
            await RevealChecks();
            InvokeButton(FindBar("小窗")!);
            await Until(() => miniMode && deck != null);
            await RevealChecks();
            AssertQA(web == active && FindBar("还原主窗口") != null, "mini shows restore in the same slot");
            await Capture("mini", CurrentControls);
            InvokeButton(FindBar("还原主窗口")!);
            await Until(() => !miniMode && deck != null);
            AssertQA(web == active, "mini roundtrip keeps same playback");
        }
        else
        {
            AssertQA(await active.ProbePlayer("!!document.querySelector('video[src^=data]')") == "true",
                "all click checks use isolated local media");
            var row = watchDetails!.Actions!;
            var buttons = row.Children.OfType<Button>().Where(b => new[] { "点赞", "投币", "收藏" }.Contains(AutomationProperties.GetName(b))).ToArray();
            AssertQA(buttons.Length == 3 && buttons.All(b=>b.Content is Canvas), "three icon-only social buttons on action row");
            await Capture("actions", row);
            await active.ProbePlayer("""
                (()=>{window.__testActions=[]; const t=document.createElement('div');t.className='video-toolbar-left';
                for(const name of ['like','coin','fav']) {
                  const a=document.createElement('div');a.className='video-'+name;
                  a.onclick=()=>{window.__testActions.push(name);if(name==='like')a.classList.toggle('on');
                    else { const dialog=document.createElement('div');dialog.className=name==='coin'?'coin-operated-m':'collection-m';
                    dialog.style.cssText="position:fixed;inset:0;background:white;z-index:1";
                    document.querySelector('#bilibili-player').style.cssText='position:fixed;inset:0;z-index:100000';
                    dialog.innerHTML='<button id="confirm">confirm</button>';dialog.firstChild.onclick=()=>window.__testActions.push('submit');document.body.append(dialog); }};
                  t.append(a);
                } document.body.append(t);return true})()
                """);
            foreach(var button in buttons)
            {
                InvokeButton(button);
                await Task.Delay(700);
                if (button == buttons[0])
                    AssertQA(AutomationProperties.GetName(button) == "取消点赞", "confirmed site state updates the like button");
                if(button != buttons[0])
                {
                    AssertQA(await active.ProbePlayer("!!document.querySelector('#confirm')") == "true",
                        "site owns selection and confirmation");
                    AssertQA(active.PromptVisible && screenPopup?.IsOpen != true &&
                        await active.ProbePlayer("document.elementFromPoint(5,5)?.closest('.coin-operated-m,.collection-m') != null") == "true",
                        "site dialog is above video and desktop controls are out of the way");
                    await active.ProbePlayer("document.querySelector('#confirm').parentElement.remove()");
                    await Task.Delay(280);
                }
            }
            AssertQA(await active.ProbePlayer("window.__testActions.join(',')") == "\"like,coin,fav\"",
                "each click reaches exactly one official control and never accepts a dialog");
        }
        EndPlayback();
    }
}
#endif
