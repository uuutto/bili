namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    public int Reactions { get; private set; }

    // The page owns the account, confirmation dialogs and state. Only invoke
    // a toolbar entry for the currently presented video and part.
    public async Task<bool> ReactAsync(Item item, int index)
    {
        if (index is < 0 or > 2 || !Visible || PromptVisible || ProfileName == null ||
            !Address.Bv(item.Id) || videoTarget?.Id != item.Id || videoTarget.Page != item.Page)
            return false;
        return await MediaScriptAsync($"window.__biliDesktop?.react('{item.Id}',{item.Page},{index})") == "true";
    }
}

internal sealed partial class Shell
{
    static readonly string[] reactionGlyphs = ["Like", "Coin", "Favorite"];
    static readonly string[] reactionNames = ["点赞", "投币", "收藏"];
    static readonly string[] activeReactions = ["取消点赞", "已投币", "管理收藏"];
    WebSurface? reacting;

    void AddReactions(WatchDetails details, StackPanel row)
    {
        var buttons = details.Reactions = new Button[3];
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var button = buttons[i] = Btn(reactionGlyphs[i], null,
                ForWatchItem(item =>
                {
                    if (details == watchDetails) Safe(() => ReactToVideo(item, index));
                }), Body, Soft, reactionNames[i], icon: 20);
            button.Width = button.Height = 36;
            button.Padding = new Thickness(0);
            row.Children.Add(button);
        }
        RefreshReactions();
    }

    void RefreshReactions()
    {
        if (watchDetails?.Reactions is not { } buttons) return;
        int mask = social?.State?.Mask ?? (CanUseAccountLater ? web!.Reactions : 0);
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            bool selected = (mask & (1 << i)) != 0;
            if (button.Tag is not bool old || old != selected)
            {
                button.Tag = selected;
                button.Background = selected ? Mark : Soft;
                button.Content = Icon(reactionGlyphs[i], selected ? Accent : Body, 20, selected && i != 1);
                Help(button, selected ? activeReactions[i] : reactionNames[i]);
            }
            button.IsEnabled = social?.Busy != true && !closing && !endingSession && (web == null ||
                reacting != web && !web.PromptVisible) && (!HasProfile || shownStream);
        }
    }

    async Task ReactToVideo(Item item, int index)
    {
        if (modal || checkingAccount || endingSession || item.Kind != MediaKind.Video || playingFromCache)
            return;
        if (nativeStream != null) { await NativeAction(index); return; }
        if (!HasProfile || viewer == null)
        {
            AccountClick(accountButton);
            return;
        }
        if (web is not { } host || !shownStream || host == reacting || host.PromptVisible) return;
        if (!CanUseAccountLater)
        {
            if (await Ask("切换到当前账号？", "这条视频是在登录前打开的。重新载入后会保留进度，请再次点击所需操作。", "重新加载")
                && web == host && now?.PartKey == item.PartKey && HasProfile)
                OpenItem(item, RetryPosition(), keepWindow: true, forceWeb:true);
            return;
        }
        reacting = host;
        RefreshReactions();
        try
        {
            bool invoked = await host.ReactAsync(item, index);
            if (!invoked && host == web)
                Toast("当前页面暂时无法" + reactionNames[index] + "，请稍后重试或在 B 站打开");
            if (invoked) await Task.Delay(500);
        }
        finally
        {
            if (reacting == host) reacting = null;
            if (!closing) RefreshReactions();
        }
    }
}
