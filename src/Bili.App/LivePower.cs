namespace Bili.Desktop;

internal sealed partial class Shell
{
    DispatcherTimer? liveDelay;
    bool hiddenEconomy;

    bool WantsHiddenEconomy()
    {
        if (!prefs.BackgroundLive || closing || !shownStream || now?.IsLive != true || web == null) return false;
        var owner = miniMode ? mini?.AppWindow : AppWindow;
        return owner != null && (!owner.IsVisible || owner.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized });
    }

    void ResetLiveDelay()
    {
        if (liveDelay == null) return;
        liveDelay.Stop();
        liveDelay.Tick -= OnLiveDelay;
        liveDelay = null;
    }

    void UpdateHiddenLive()
    {
        if (WantsHiddenEconomy())
        {
            if (!hiddenEconomy && liveDelay == null)
            {
                liveDelay = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                liveDelay.Tick += OnLiveDelay;
                liveDelay.Start();
            }
            return;
        }
        ResetLiveDelay();
        if (!hiddenEconomy) return;
        hiddenEconomy = false;
        if (!closing && shownStream) SyncComments();
    }

    void OnLiveDelay(object? sender, object args)
    {
        if (!ReferenceEquals(sender, liveDelay)) return;
        ResetLiveDelay();
        if (!WantsHiddenEconomy()) return;
        hiddenEconomy = true;
        SyncComments();
    }
}
