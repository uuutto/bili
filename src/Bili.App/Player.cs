using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Microsoft.Web.WebView2.Core;
using Microsoft.UI.Input;
using Windows.UI.Core;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    Item? now;
    bool miniMode, minimal, theater, embeddedFull, playingFromCache;
    int startAt;
    bool offerRestart;
    CancellationTokenSource? playerWork;
    WebSurface? web;
    MediaPlayer? media;
    MediaSource? source;
    MediaPlayerElement? nativeView;
    Transport? transport;
    WeakReference<MediaPlayerElement>? spareSurface;
    Action? detachNativeEvents;
    Grid? screen;
    Grid? watch;
    Border? nextBox;
    FrameworkElement? captionArea;
    Grid? watchTools;
    string playerNotice = "";
    bool canDetach;
    MiniPlayer? mini;
    DispatcherTimer? positionTimer;
    long lastPosition;
    long grantEnd;
    int generation;
    int presentationAttempt;
    bool shownStream;
    bool mutedForCheck = false;
    public void OpenLocal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") || !Address.VideoFile(path) || !File.Exists(path))
        {
            Toast("请选取可用的本机视频，例如 MP4。");
            return;
        }
        OpenItem(Item.Local(path, Path.GetFullPath(path) == SamplePath ? "晨湖 · 无声短片" : null));
    }
    Target? pendingSiteTarget;
    void OpenTarget(Target target, bool keepWindow = false)
    {
        var candidate = now?.Kind == target.Kind && now.Id == target.Id ? now :
            pages.Values.SelectMany(p => p.Items).FirstOrDefault(x => x.Kind == target.Kind && x.Id == target.Id);
        var item = candidate?.AtPage(target.Page) ?? new Item { Kind = target.Kind, Id = target.Id, Title = (target.Kind == MediaKind.Live ? "直播间 " : "") + target.Id, Page = target.Page };
        OpenItem(item, target.Seconds, keepWindow);
    }
    bool pauseNativeOnOpen;
    void OpenItem(Item item, int? seconds = null, bool keepWindow = false, bool allowResume = true, LaterSource? later = null, bool forceWeb = false, bool pauseOnOpen = false)
    {
        if (closing || modal)
            return;
        long clicked = Environment.TickCount64;
        CancelIntent();
        if (search.FocusState != FocusState.Unfocused)
            collapse.Focus(FocusState.Programmatic);
        if (!keepWindow && miniMode && seconds == null && allowResume && now?.PartKey == item.PartKey)
        {
            laterSource = later;
            ToggleMini();
            return;
        }
        if (keepWindow && now?.Key == item.Key)
            later ??= laterSource;
        if (automaticRefresh)
            CancelBrowse();
        var preview = GetThumbnail(item.Cover);
        if (!OnWatch)
            RememberScroll();
        var prepared = TakeNext(item);
        // Renew priority before tearing down the last player so that a rapid
        // switch cannot release a burst of queued cover downloads.
        covers.PrioritizePlayback(true);
        bool continuing = keepWindow && now != null;
        if (continuing)
            ReleaseRenderer(keepWindow: true, switching: true);
        else if (now != null)
            EndPlayback(refreshList: false, switching: true);
        offerRestart = false;
        pauseNativeOnOpen = pauseOnOpen;
        timing = new PlayTiming(clicked);
        ResetWatchState();
        playQueue.Remove(item);
        UpdateQueueEntry();
        siteControls = false;
        savedToAccount = null;
        ResetQuality();
        laterBusy = false;
        shownStream = false;
        grantEnd = 0;
        startAt = item.IsLive ? 0 : PlaybackPolicy.Resume(seconds, 0, item.Duration);
        canDetach = false;
        playerNotice = "正在准备播放…";
        playingFromCache = false;
        minimal = item.IsLive && prefs.MinimalLive;
        if (!continuing)
            theater = false;
        embeddedFull = false;
        HideContinue();
        laterSource = later;
        now = item;
        poster = preview;
        playerWork = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        if (miniMode)
        {
            mini!.SwitchItem(item);
            MessageContent(mini.Surface);
        }
        int seq = ++generation;
        var token = playerWork.Token;
        Safe(() => BeginPlayback(item, prepared, seconds, allowResume, seq, token, forceWeb));
    }
    Item? recentVideo;
    long recentVideoUntil;
    async Task<Item> GetPlaybackDetails(Item item, CancellationToken token)
    {
#if BILI_QA
        if (UsingOfflinePlayer)
            return item.Id == "av90210" ? FixtureVideo.AtPage(item.Page) : item;
#endif
        // One short-lived public record is enough for a replay or a P switch.
        // Never reuse live status or a profile-specific lookup.
        if (item.Kind == MediaKind.Video && !HasProfile && recentVideo is { } prior && prior.Id == item.Id &&
            Environment.TickCount64 < recentVideoUntil && prior.Parts.Any(p => p.Number == item.Page))
        {
#if BILI_QA
            MarkOpen("reused public metadata");
#endif
            return prior.AtPage(item.Page);
        }
#if BILI_QA
        MarkOpen("metadata requested");
#endif
        try
        {
            var data = await catalog.DetailAsync(new Target(item.Kind, item.Id, item.Page), item, token);
            token.ThrowIfCancellationRequested();
            if (!HasProfile && data.Kind == MediaKind.Video)
            {
                recentVideo = data;
                recentVideoUntil = Environment.TickCount64 + 90_000;
            }
            return data;
        }
        catch (CatalogError error) when (error.RateLimited || error.Message.Contains("网络") || error.Message.Contains("超时"))
        {
            token.ThrowIfCancellationRequested();
            Toast("资料暂不可用，尝试打开官方播放器");
            return item with
            {
                OnAir = null
            };
        }
        finally
        {
#if BILI_QA
            if (!token.IsCancellationRequested)
                MarkOpen("metadata ready");
#endif
        }
    }
    async Task PreparePlayer(WebSurface host, Item item, CancellationToken token)
    {
#if BILI_QA
        host.MarkOpen = MarkOpen;
        MarkOpen("opening playback context");
#endif
        var sample = timing;
        var warmed = standby.Warmed;
        var reused = standby.Reused;
        var context = await ResolvePlaybackContextAsync(token);
        token.ThrowIfCancellationRequested();
        host.BeginLease(context);
        var window = miniMode ? mini!.Hwnd : Handle;
        if (item.Kind == MediaKind.Video && CanReservePlayer &&
            await standby.AttachAsync(host, context, window, token))
            sample.Mode = standby.Warmed != warmed ? "预热" : standby.Reused != reused ? "复用" : "冷启动";
        else
        {
            standby.Discard();
            token.ThrowIfCancellationRequested();
            await host.PrepareAsync(window, context, token);
        }
        token.ThrowIfCancellationRequested();
        sample.Controller = sample.Elapsed;
        if (item.Kind == MediaKind.Video)
            await host.PrepareVideoScript(prefs.Muted || mutedForCheck, PlaybackPolicy.Comments(prefs, false, false));
    }
    async Task BeginPlayback(Item item, PreparedRead? prepared, int? seconds, bool allowResume, int seq, CancellationToken token, bool forceWeb)
    {
        using var transfer = prepared?.Work;
        void ShowPage(bool deferActions)
        {
            RenderWatch(deferActions);
#if BILI_QA
            if (poster != null)
                MarkOpen("card cover assigned");
#endif
            _ = ReadPosterAsync(item.Cover, seq, token);
        }
        try
        {
            var cached = cache.Find(item);
            bool attempt = cached == null && !forceWeb && prefs.NativeVod && item.Kind == MediaKind.Video && item.EmbedAllowed;
            if (!attempt) ShowPage(false);
            if (cached != null || item.Kind != MediaKind.Video) transfer?.Cancel();
            if (cached == null) cache.ForgetPrepared();
            if (cached != null || item.Kind != MediaKind.Video)
                standby.Discard();
            string? local = null;
            if (cached != null)
            {
                SetPlayerMessage("正在校验离线文件…");
                var lease = await cache.OpenVerifiedAsync(cached, token);
                if (token.IsCancellationRequested || seq != generation)
                {
                    lease.Dispose();
                    return;
                }
                verifiedFile = lease;
                local = lease.Path;
                item = cached.Media;
                playingFromCache = true;
                grantEnd = cached.Expires;
            }
            else if (item.Kind == MediaKind.File)
            {
                local = item.SourceFile;
                if (string.IsNullOrEmpty(local) || !File.Exists(local))
                    throw new InvalidDataException("源文件已移动或缓存已删除。");
            }
            else
            {
                if (item.Kind == MediaKind.Video) TrackOnlineStart();
                var sample = timing;
                async Task<Item> Details()
                {
                    var result = await ResolveDetails(item, prepared, token);
                    sample.Details = sample.Elapsed;
                    return result;
                }
                if (attempt)
                {
                    standby.Discard();
                    // Start the public lookup and blank account controller before XAML layout.
                    var details = Details();
                    var prepare = PrepareNativeVideo(details, sample, token);
                    ShowPage(true);
                    await Task.WhenAll(details, prepare);
                    token.ThrowIfCancellationRequested();
                    item = await details;
                }
                if (nativeStream == null)
                {
                    var host = new WebSurface { Options = prefs };
                    web = host;
                    var template = WebSurface.ReadControls();
                    host.Timing = stage =>
                    {
                        long at = sample.Elapsed;
                        switch (stage)
                        {
                            case "navigation" when sample.Navigation < 0: sample.Navigation = at; break;
                            case "dom" when sample.Dom < 0: sample.Dom = at; break;
                            case "visible" when sample.Visible < 0: sample.Visible = at; break;
                            case "frame" when sample.Frame < 0: sample.Frame = at; break;
                            case "motion" when sample.Motion < 0: sample.Motion = at; break;
                        }
                    };
                    var prepare = PreparePlayer(host, item, token);
                    var details = attempt ? Task.FromResult(item) : Details();
                    await Task.WhenAll(prepare, details, template);
                    item = await details;
                    if (attempt)
                    {
                        sample.Mode = "网页回退";
                        if (seq == generation && !token.IsCancellationRequested && item.EmbedAllowed)
                            Toast("未取得兼容的原生播放源，已切换到官方播放器");
                    }
                }
            }
            if (token.IsCancellationRequested || seq != generation)
                return;
            // Look up the canonical BV/part after resolving links and cache entries.
            if (!item.IsLive && seconds == null && allowResume && prefs.StoreHistory && prefs.ResumePlayback)
                startAt = PlaybackPolicy.Resume(null, db.Position(item), item.Duration);
            offerRestart = seconds == null && startAt > 0;
            if (laterSource == null && item.Collection is { } series)
            {
                laterSource = new LaterSource(null, "", series.Episodes, [], series.Title);
                if (watchDetails != null) watchDetails.RelatedFor = null;
            }
            bool render = attempt || item != now || playingFromCache || item.Collection != null;
            if (laterSource is { } source && now is { } requested && requested.Key != item.Key)
            {
                // Keep the original list order when an av link resolves to its canonical BV.
                if (source.Positions.Remove(requested.Key, out int position))
                    source.Positions.TryAdd(item.Key, position);
                laterSource = source with { Items = source.Items.Select(i => i.Key == requested.Key ? item : i).DistinctBy(i => i.Key).ToArray() };
            }
            now = item;
            if (item.OnAir == false)
            {
                FailPlayback("主播暂未开播。可以先关注这个房间。");
                return;
            }
            if (item.IsLive && !item.EmbedAllowed)
            {
                FailPlayback("该视频不支持外部播放，请在 B 站查看。");
                return;
            }
            // The canonical BV, part and resume position are now known.
            // Start fetching the official page before rebuilding the sidebar.
            if (local == null && nativeStream == null && !item.IsLive)
            {
                await OpenOnline(web!, item, seconds.HasValue, seq, token);
                if (token.IsCancellationRequested || seq != generation)
                    return;
            }
            // Let Media Foundation open the tracks while we build the action row.
            if (nativeStream != null)
            {
                if (startAt == 0 && !pauseNativeOnOpen && !memoryTight && !lowHeadroom &&
                    prefs.Performance != PerformanceMode.Economy) nativeStream.Prime();
                StartNative(nativeStream.CreateSource(), seconds.HasValue, seq);
                _ = GuardNativeStartup(seq, token);
            }
            if (miniMode)
                mini!.SwitchItem(item);
            else if (render)
            {
#if BILI_QA
                MarkOpen("updating details");
#endif
                UpdateWatchDetails(item);
                ResizePlayer();
            }
            if (local != null)
                await OpenNative(local, seconds.HasValue, seq, token);
            else if (item.IsLive)
                await OpenOnline(web!, item, seconds.HasValue, seq, token);
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested || seq != generation)
                return;
            if (nativeStream != null)
            {
                SwitchToOfficial(true);
                return;
            }
            if (error is not CatalogError)
                App.Log(error);
            FailPlayback(error is CatalogError or InvalidDataException ? error.Message :
                item.Kind == MediaKind.File || playingFromCache ? "无法播放此文件，请检查文件和 Windows 媒体组件。" : "无法初始化播放器，请重试或在 B 站打开。");
        }
    }
    async Task OpenNative(string path, bool explicitTime, int seq, CancellationToken token)
    {
        cache.SetLocalPlayback(true);
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (token.IsCancellationRequested || seq != generation)
            return;
        previewFile = file;
        StartNative(MediaSource.CreateFromStorageFile(file), explicitTime, seq);
    }
    void StartNative(MediaSource input, bool explicitTime, int seq)
    {
        source = input;
        var player = new MediaPlayer { AutoPlay = false, IsMuted = prefs.Muted || mutedForCheck };
        media = player;
        if (prefs.Volume > 0)
            player.Volume = prefs.Volume / 100d;
        void Error(MediaPlayer sender, MediaPlayerFailedEventArgs e) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation != seq || media != player) return;
            if (nativeStream != null) SwitchToOfficial(true);
            else FailPlayback("系统无法解码此视频，请换用兼容的 MP4。");
        });
        void Opened(MediaPlayer sender, object args) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation != seq || media != player)
                return;
            var session = player.PlaybackSession;
            double length = session.NaturalDuration.TotalSeconds;
            int resume = explicitTime ? startAt : PlaybackPolicy.Resume(null, startAt, length);
            transport?.SetSpeed(prefs.Speed);
            if (resume > 0 && length > 0 && session.CanSeek)
                session.Position = TimeSpan.FromSeconds(Math.Min(resume, Math.Max(0, length - .1)));
            RecordReady();
            shownStream = true;
            canDetach = true;
            playerNotice = "";
            PresentPicture();
            player.PlaybackSession.PositionChanged += ObserveNativeMotion;
            MountNative();
            sessionComments = nativeStream != null && PlaybackPolicy.Comments(prefs, false, false);
            if (nativeStream != null)
            {
                RefreshLaterAction();
                RefreshReactions();
                if (!miniMode && now != null && watchDetails?.Byline is { } line) UpdateByline(now, line);
            }
            AttachPlayerBar();
            if (pauseNativeOnOpen) { player.Pause(); StartNativeSocial(); }
            else player.Play();
            StartClock();
        });
        void Ended(MediaPlayer sender, object args) => DispatcherQueue.TryEnqueue(() =>
        {
            if (seq == generation && player == media)
                CompletePlayback();
        });
        player.MediaFailed += Error;
        player.MediaOpened += Opened;
        player.MediaEnded += Ended;
        detachNativeEvents = () =>
        {
            player.PlaybackSession.PositionChanged -= ObserveNativeMotion;
            player.MediaFailed -= Error;
            player.MediaOpened -= Opened;
            player.MediaEnded -= Ended;
        };
        // Reuse an unmounted control when rapidly switching files. This cache
        // cannot keep either a video session or a XAML surface alive on its own.
        if (spareSurface == null || !spareSurface.TryGetTarget(out nativeView))
        {
            nativeView = new MediaPlayerElement { AreTransportControlsEnabled = false, IsHitTestVisible = false, Stretch = Stretch.Uniform, AutoPlay = false, HorizontalAlignment = Horizontal.Stretch, VerticalAlignment = Vertical.Stretch };
            spareSurface = new(nativeView);
        }
        nativeView.SetMediaPlayer(player);
        transport = new Transport(player, PictureGesture, ShowScreenControls, NativeChanged, NativePositionChanged);
        BindNativeHold(transport.Taps);
        player.Source = nativeStream?.Dash != null ? new MediaPlaybackItem(input) : source;
        if (!pauseNativeOnOpen) player.Play();
    }
    void StartClock()
    {
        positionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        positionTimer.Tick += PlaybackTick;
        positionTimer.Start();
    }

    void PlaybackTick(object? sender, object args)
    {
        if (sender is not DispatcherTimer timer || timer != positionTimer || closing || media == null) return;
        if (grantEnd > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= grantEnd)
        {
            FailPlayback("此文件的离线许可已过期。");
            return;
        }
        SavePosition();
        ReportNativePosition();
        ConsiderNext();
    }
    async Task OpenOnline(WebSurface host, Item item, bool explicitTime, int seq, CancellationToken token)
    {
        bool quiet = prefs.Muted || mutedForCheck;
        sessionComments = PlaybackPolicy.Comments(prefs, item.IsLive, false);
        bool comments = sessionComments && !minimal;
        var link = item.IsLive ? Address.Embed(item, quiet, comments) : Address.Watch(item, explicitTime || startAt > 0 ? startAt : null);
        host.BeforeDocumentChange += () =>
        {
            if (host == web && seq == generation)
                SavePosition();
        };
        host.VideoRequested += target => DispatcherQueue.TryEnqueue(() =>
        {
            if (host != web || seq != generation || closing)
                return;
            if (modal)
                pendingSiteTarget = target;
            else
                OpenTarget(target, keepWindow: true);
        });
        host.ClockChanged += () =>
        {
            if (host == web && seq == generation)
            {
                RefreshTimeline();
                SaveWebClock();
                ConsiderNext();
            }
        };
        host.SoundChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (host == web && seq == generation)
            {
                UpdateWebMemory();
                RefreshSound();
            }
        });
        host.SpaceReleased += () => DispatcherQueue.TryEnqueue(() => { if (host == web && generation == seq) EndSpace(); });
        host.Shortcut += (key, repeat) => DispatcherQueue.TryEnqueue(() =>
        {
            if (seq == generation && host == web) PlaybackShortcut(key, repeat);
        });
        host.Failed += () => DispatcherQueue.TryEnqueue(() => { if (seq == generation) FailPlayback("官方播放器加载失败，可重试或在 B 站打开。"); });
        host.External += url => DispatcherQueue.TryEnqueue(() => { if (seq == generation) OpenUrl(url); });
        host.Fullscreen += full => DispatcherQueue.TryEnqueue(() =>
        {
            if (host != web || seq != generation || embeddedFull == full)
                return;
            embeddedFull = full;
            if (full != IsPlayerFullScreen)
                SetFullScreen(full);
        });
        host.Status += message => DispatcherQueue.TryEnqueue(() =>
        {
            if (seq != generation || host != web)
                return;
            if (message == "hold-start") { StartMouseHold(); return; }
            if (message == "hold-end") { StopMouseHold(); return; }
            if (message is "reactions" or "prompt-open" or "prompt-closed")
                RefreshReactions();
            if (message == "media-replaced")
            {
                if (shownStream)
                    AttachPlayerBar();
                return;
            }
            if (message is "buffering" or "buffered")
            {
                if (message == "buffering")
                {
                    deck?.ShowMessage("缓冲中");
                    ShowScreenControls();
                    Toast("正在缓冲，可从播放栏的「更多」重新加载");
                }
                else
                    deck?.ShowMessage("");
                return;
            }
            if (message == "prompt-open")
            {
                mini?.SetPassThrough(false);
                CancelNext();
                CancelSpace();
                qualityFlyout?.Hide();
                deck?.Menu?.Hide();
                ClosePoster();
                ConcealBar();
                return;
            }
            if (message == "prompt-closed")
            {
                ShowScreenControls();
                return;
            }
            if (message == "editing")
            {
                CancelSpace();
                return;
            }
            if (message == "watching")
            {
                covers.PrioritizePlayback(false);
                MarkWatching();
                return;
            }
            if (message == "part-ended")
            {
                CompletePlayback();
                return;
            }
            if (message == "show-timeline")
            {
                ShowScreenControls();
                return;
            }
            if (message == "toggle-fullscreen")
            {
                ToggleFullScreen();
                return;
            }
            if (message == "page-loading")
            {
                ResetWatchState();
                DetachScreenControls();
                shownStream = canDetach = false;
                ResetQuality();
                DrawQuality();
                RefreshTimeline();
                RefreshSound();
                SetPlayerMessage("正在连接 B 站播放器…");
                RefreshVideoBounds();
                _ = AwaitPlayer(seq, token);
                return;
            }
            if (message == "ended")
            {
                FailPlayback("本场直播已结束。");
                return;
            }
            if (message == "quality-changed")
                Safe(() => ReadQualityAsync(host));
            if (message == "click-to-start")
                Toast("点击播放器即可开始观看");
            if (message == "site-prompt")
                Toast("请先在播放器内处理 B 站提示");
            if (message is "media-ready" or "playing" || item.IsLive && message == "frame-ready")
            {
                if (!shownStream) RecordReady();
                shownStream = true;
                canDetach = true;
                RefreshReactions();
                bool needsBar = deck == null;
                RefreshLaterAction();
                RefreshWebTransport();
                RefreshTimeline();
                if (!item.IsLive && !autoQualityApplied)
                    Safe(() => ReadQualityAsync(host));
                playerNotice = "";
                if (needsBar)
                {
                    PresentPicture();
                    AttachPlayerBar();
                }
                if (message == "media-ready")
                    _ = host.SetBarAsync(!siteControls);
                if (item.IsLive && message == "playing")
                    MarkWatching();
                if (item.IsLive && message == "frame-ready")
                    SyncComments();
                RefreshVideoBounds();
            }
        });
        SetPlayerMessage("正在连接 B 站播放器…");
        await host.NavigateAsync(link, token, quiet, comments);
        if (token.IsCancellationRequested || seq != generation)
            return;
        RefreshVideoBounds();
        _ = AwaitPlayer(seq, token);
    }
    async Task AwaitPlayer(int seq, CancellationToken token)
    {
        int attempt = ++presentationAttempt;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(22), token);
            if (!token.IsCancellationRequested && seq == generation && attempt == presentationAttempt && !shownStream)
                FailPlayback("暂时没有加载到视频画面，请检查网络或登录状态后重试。");
        }
        catch (OperationCanceledException) { }
    }
    void SetPlayerMessage(string text)
    {
        playerNotice = text;
        if ((miniMode ? mini?.Surface : screen) is { } target && !shownStream)
        {
            if (playerWork != null && target.Children.LastOrDefault() is StackPanel stack && stack.Children.LastOrDefault() is TextBlock message)
                message.Text = text;
            else
                MessageContent(target);
        }
    }
    void MessageContent(Grid host)
    {
        host.Children.Clear();
        AddPoster(host);
        var loading = Stack(12);
        loading.HorizontalAlignment = Horizontal.Center;
        loading.VerticalAlignment = Vertical.Center;
        loading.Margin = new Thickness(16);
        if (playerWork != null)
            loading.Children.Add(new ProgressRing { IsActive = true, Width = 30, Height = 30, Foreground = White });
        else
            loading.Children.Add(Icon(now?.IsLive == true ? "Radio" : "CirclePlay", White, 30));
        var description = Text(playerNotice, 14, White, false, 5);
        description.MaxWidth = 480;
        description.Margin = new Thickness(8, 0, 8, 0);
        description.TextAlignment = TextAlignment.Center;
        loading.Children.Add(description);
        if (playerWork == null && now != null)
        {
            var controls = Stack(8, true);
            controls.HorizontalAlignment = Horizontal.Center;
            controls.Children.Add(Btn("RefreshCw", "重试", () => { if (now != null) OpenItem(now, startAt, later: laterSource); }, White, Paint("253936")));
            if (now.PublicUrl is string url)
                controls.Children.Add(Btn("ExternalLink", "在 B 站打开", () => OpenUrl(url), White, Paint("253936")));
            loading.Children.Add(controls);
        }
        host.Add(loading);
    }
    void FailPlayback(string why)
    {
        if (now == null)
            return;
        startAt = RetryPosition();
        ReleaseRenderer(allowReuse: false);
        if (miniMode)
        {
            FinishMini();
            if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
                p.Restore();
        }
        playerNotice = why;
        minimal = theater = embeddedFull = false;
        RenderWatch();
    }
    void ReleaseRenderer(bool keepWindow = false, bool allowReuse = true, bool switching = false)
    {
        CloseDiscussion(false);
        discussionButton = null;
        ReportNativePosition(flush:true);
        social = null;
        StopNativeComments();
        commentCache = null;
        generation++;
        ResetLiveDelay();
        hiddenEconomy = false;
        DropMiniWindow();
        if (!switching) covers.PrioritizePlayback(false);
        CancelNext();
        CancelCardRelease();
        pendingSiteTarget = null;
        ClosePoster();
        poster = null;
        RememberSound();
        if (keepWindow)
            DetachScreenControls();
        else
            ExitScreenForClose();
        timeline = null;
        qualityFlyout?.Hide();
        ReleaseFrames();
        playerWork?.Cancel();
        playerWork?.Dispose();
        playerWork = null;
        if (positionTimer != null)
        {
            positionTimer.Stop();
            positionTimer.Tick -= PlaybackTick;
            positionTimer = null;
        }
        SavePosition();
        if (watching && prefs.StoreHistory && prefs.ResumePlayback) db.SetRecovery(null);
        canDetach = false;
        shownStream = false;
        ReleaseWebPlayer(allowReuse);
        detachNativeEvents?.Invoke();
        detachNativeEvents = null;
        var prior = media;
        media = null;
        if (prior?.PlaybackSession.CanPause == true)
            prior.Pause();
        UnmountNative();
        transport?.Dispose();
        transport = null;
        if (nativeView != null)
        {
            if (nativeView.IsFullWindow)
                nativeView.IsFullWindow = false;
            nativeView.SetMediaPlayer(null);
            nativeView = null;
        }
        if (prior != null)
            prior.Source = null;
        source?.Dispose();
        source = null;
        prior?.Dispose();
        nativeStream?.Dispose();
        nativeStream = null;
        nativeProfile = null;
        verifiedFile?.Dispose();
        verifiedFile = null;
        cache.SetLocalPlayback(false);
    }
    void EndPlayback(bool refreshList = true, bool switching = false)
    {
        if (now == null)
            return;
        ReleaseRenderer(switching: switching);
        FinishMini();
        now = null;
        laterSource = null;
        minimal = theater = embeddedFull = playingFromCache = false;
        watch = null;
        screen = null;
        watchTools = null;
        ResetTransportButtons();
        captionArea = null;
        watchDetails = null;
        nextBox = null;
        playHost.Child = null;
        playHost.Visible(false);
        pageHost.Visible(true);
        if (refreshList)
        {
            RestoreCards();
            RefreshContinue();
        }
        if (closing)
            return;
        ResizeLayout();
        if (refreshList && LibraryRoute)
        {
            if (route == PageId.Dynamics && AccountMode && List.Loaded)
                ApplyFeed(true);
            else
                LocalPage();
        }
        if (route == PageId.Cache)
            RenderCache();
        UpdateTop();
    }

    void RenderWatch(bool deferActions = false)
    {
        if (now == null || closing || miniMode)
            return;
        Item item = now;
        CloseDiscussion(false);
        discussionButton = null;
        ClosePoster();
        DetachScreenControls();
        bool full = FullView;
        bool live = item.IsLive;
        UnmountNative();
        playHost.Visible(true);
        pageHost.Visible(false);
        SuspendCards();
        playHost.Background = full ? Black : Paper;
        watch = Matrix("* a", "a * a a");
        watch.ColumnSpacing = 0;
        watch.Margin = full ? new Thickness(0) : new Thickness(28, 4, 25, 0);
        playHost.Child = watch;
        watchTools = Matrix("a * a", "a");
        watchTools.Margin = full ? new Thickness(9, 5, 147, 5) : new Thickness(0, 2, 0, 13);
        ResetTransportButtons();
        var left = Btn("ArrowLeft", full ? (minimal ? "退出极简" : "退出专注") : "返回" + RouteName, Back, full ? White : Subtle, tip: "返回  Esc");
        left.Padding = Inset(7, 0);
        watchTools.Add(ToolbarButton(520, left));
        var title = full ? Text(item.Title, 13, Paint("C8D1D1")) : Text(item.Title, 19, Body, true, 2);
        var info = watchDetails = new WatchDetails(title);
        if (full)
        {
            title.Margin = new Thickness(12, 0, 12, 0);
            watchTools.Add(title, 1);
        }
        var ops = Stack(5, true);
        if (item.Kind != MediaKind.File && !playingFromCache)
        {
            siteAction = Btn("SlidersHorizontal", "桌面控件", () => Safe(() => ShowNativeSiteControls(false)),
                full ? White : Accent, full ? Paint("27353C") : Mark, "返回桌面控制栏  B");
            ops.Children.Add(ToolbarButton(780, siteAction));
            RefreshSiteButton();
        }
        if (item.Kind == MediaKind.Video && !full && !playingFromCache)
        {
            discussionButton = Plain("Discussion", DiscussionLabel, ForWatchItem(ToggleDiscussion));
            Help(discussionButton, "展开评论区");
            ops.Children.Add(ToolbarButton(550, discussionButton));
        }
        if (item.PublicUrl != null && !full)
            ops.Children.Add(ToolbarButton(850, Btn("ExternalLink", "在 B 站打开", ForWatchItem(current =>
            {
                if (current.PublicUrl is string url)
                    OpenUrl(url);
            }), Subtle, tip: "在默认浏览器打开")));
        if (live && !full)
            ops.Children.Add(ToolbarButton(810, Btn("SlidersHorizontal", "显示设置", () => ShowLiveOptions(), Subtle, tip: "直播显示设置")));
        watchTools.Add(ops, 2);
        watchTools.Visible(!windowFull);
        watch.Add(watchTools, 0, 0, 2);
        screen = Matrix();
        screen.CornerRadius = new CornerRadius(full ? 0 : 10);
        screen.Background = Black;
        BindVideoSurface(screen);
        screen.SizeChanged += (_, _) => RefreshVideoBounds();
        screen.Loaded += (_, _) => RefreshVideoBounds();
        watch.Add(screen, 0, 1);
        screen.HorizontalAlignment = Horizontal.Stretch;
        screen.VerticalAlignment = Vertical.Stretch;
        if (!shownStream)
            MessageContent(screen);
        if (nativeView != null && shownStream)
            MountNative();
        if (shownStream)
            AttachPlayerBar();
        captionArea = null;
        nextBox = null;
        if (!full)
        {
            var details = Stack(9);
            details.Margin = new Thickness(0, 14, 0, 14);
            details.Children.Add(title);
            info.Byline = Text("", 13, Subtle);
            details.Children.Add(info.Byline);
            info.Actions = Stack(7, true);
            var actionScroll = new ScrollViewer
            {
                Content = info.Actions,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Height = 45,
                IsTabStop = false
            };
            actionScroll.SizeChanged += (_, e) => FitWatchActions(info, e.NewSize.Width);
            details.Children.Add(actionScroll);
            captionArea = details;
            watch.Add(details, 0, 3);
            UpdateWatchDetails(item, deferActions);
        }
        ResizeLayout();
        UpdateTop();
        DispatcherQueue.TryEnqueue(() => { if (OnWatch) RefreshVideoBounds(); });
    }
    void RenderRelated(Item[] items, bool live, bool offline, LaterSource? source = null)
    {
        nextBox = new Border { Padding = new Thickness(22, 0, 0, 10) };
        var related = Stack(13);
        related.Children.Add(Text(source != null ? source.Group ?? "稍后再看" : offline ? "其他缓存" : live ? "也在直播" : "接着看", 16, Body, true));
        if (source != null)
            related.Children.Add(Text((source.Group != null ? source.Profile == null ? "视频合集" : "收藏夹" : source.Profile == null ? "本机" : "B 站账号") + $" · 另有 {items.Length} 条", 12, Subtle));
        int index = 0, seq = generation;
        Button? more = null;
        void Append()
        {
            if (more != null) related.Children.Remove(more);
            int end = Math.Min(index + 8, items.Length);
            for (; index < end; index++)
            {
                var next = items[index];
                var box = Stack(7);
                var art = Thumbnail(next, 430, offline, personal: source?.Profile != null);
                art.Height = 119;
                box.Children.Add(art);
                box.Children.Add(Text(next.Title, 14, Body, true, 2));
                box.Children.Add(Text(next.Author, 12, Subtle));
                void Play()
                {
                    if (generation != seq || source != laterSource) return;
                    int position = source?.Positions.GetValueOrDefault(next.Key) ?? 0;
                    OpenItem(next, prefs.ResumePlayback && position > 0 ? position : null, keepWindow: source != null, later: source);
                }
                var action = Btn(null, null, Play, tip: next.Title);
                action.Tag = next;
                action.Content = box;
                if (!live)
                    AddContextMenu(action, next, Play);
                action.Padding = new Thickness(0);
                action.ClearValue(FrameworkElement.HeightProperty);
                action.HorizontalContentAlignment = Horizontal.Stretch;
                action.HorizontalAlignment = Horizontal.Stretch;
                related.Children.Add(action);
            }
            if (index < items.Length)
                related.Children.Add(more ??= Plain("ChevronDown", "显示更多", Append));
        }
        Append();
        if (items.Length == 0)
        {
            related.Children.Add(Text(source != null ? "列表中暂无其他视频。" : live ? "浏览正在开播的房间。" : "从发现页继续挑选视频。", 13, Subtle, false, 3));
            if (source == null)
                related.Children.Add(Plain("Compass", live ? "浏览直播" : "发现更多", () => Navigate(live ? PageId.Live : PageId.Home)));
        }
        nextBox.Child = Scroll(related);
        watch!.Add(nextBox, 1, 1, 1, 3);
    }
    void ResizePlayer()
    {
        if (!OnWatch || watch == null || screen == null)
            return;
        ResizeTransport();
        PositionScreenControls();
        bool below = discussion != null && AvailableWidth < 740;
        if (discussion?.Panel is { } panel)
        {
            Grid.SetColumn(panel, below ? 0 : 1);
            Grid.SetRow(panel, below ? 2 : 1);
            Grid.SetRowSpan(panel, below ? 1 : 3);
            panel.Padding = below ? new Thickness(0, 8, 0, 4) : new Thickness(18, 0, 0, 10);
            panel.Width = below ? double.NaN : Math.Clamp(AvailableWidth * .32, 272, 406);
            panel.Height = below ? Math.Clamp((height - 130) * .49, 170, 334) : double.NaN;
        }
        if (nextBox != null)
        {
            bool show = discussion == null && AvailableWidth >= 940 && height >= 615;
            nextBox.Visible(show);
            nextBox.Width = show ? Math.Clamp(AvailableWidth * .237, 230, 300) : 0;
        }
        if (captionArea != null)
            captionArea.Visible(height > 525 && !below);
        if (!FullView)
        {
            double expected = AvailableWidth - 53 - (below ? 0 : discussion?.Panel.Width ?? (nextBox?.Visibility == Visibility.Visible ? nextBox.Width : 0));
            screen.MaxHeight = Math.Max(150, Math.Ceiling(expected * 9 / 16));
            watch.RowDefinitions[1].MaxHeight = screen.MaxHeight;
        }
        RefreshVideoBounds();
    }
    async Task ChoosePart(Item item)
    {
        var list = new ListView
        {
            MaxHeight = 366,
            MinWidth = 260,
            SelectionMode = ListViewSelectionMode.Single,
            ItemsSource = item.Parts.Select(p => $"P{p.Number}   {p.Title}   ·   {Display.Duration(p.Duration)}").ToList(),
            SelectedIndex = Array.FindIndex(item.Parts, p => p.Number == item.Page)
        };
        if (await Dialog("选择分 P", list, "播放") != ContentDialogResult.Primary || list.SelectedIndex < 0)
            return;
        var selected = item.Parts[list.SelectedIndex];
        if (selected.Number != item.Page)
            OpenItem(item.AtPage(selected.Number), keepWindow: true);
    }
    void ToggleMinimal()
    {
        if (!OnWatch || now?.IsLive != true)
            return;
        minimal = !minimal;
        theater = false;
        if (windowFull)
            SetFullScreen(false, false);
        SyncComments();
        RenderWatch();
    }
    void ToggleTheater()
    {
        if (!OnWatch)
            return;
        if (windowFull)
        {
            SetFullScreen(false);
            return;
        }
        theater = !theater;
        if (theater && minimal)
        {
            minimal = false;
            SyncComments();
        }
        RenderWatch();
    }
    void SyncComments()
    {
        if (now?.IsLive == true)
        {
            web?.Message(!hiddenEconomy && !minimal && !miniMode && sessionComments ? "danmaku-on" : "danmaku-off");
            web?.Message(hiddenEconomy || PlaybackPolicy.LowLive(prefs, minimal, miniCompact) ? "quality-low" : "quality-normal");
        }
        DrawComments();
    }
    void ShowLiveOptions()
    {
        if (watchTools == null)
            return;
        Safe(async () =>
        {
            var dm = Toggle(prefs.LiveDanmaku, "画面弹幕", _ => { });
            var lite = Toggle(prefs.MinimalLive, "进房默认极简", _ => { });
            var background = Toggle(prefs.BackgroundLive, "后台直播节能", _ => { });
            var save = Toggle(prefs.MinimalEconomy, "极简模式节能", _ => { });
            var box = Stack(15, false, Setting("画面弹幕", "由官方播放器控制。极简和小窗会请求关闭。", dm),
                Setting("进房默认极简", "下次打开直播间时，只保留画面和控制栏。", lite),
                Setting("极简模式节能", "尽量使用房间提供的较低画质。退出极简后恢复。", save),
                Setting("后台直播节能", "播放窗口最小化 4 秒后尝试降低画质并关闭弹幕，恢复时还原。", background),
                Text("当前版本不接入独立聊天、礼物和榜单。音量与画质可在播放器中调节。", 13, Subtle, false, 0));
            if (await Dialog("直播显示设置", box, "应用") == ContentDialogResult.Primary)
            {
                SetPreference(prefs with
                {
                    LiveDanmaku = dm.IsOn,
                    MinimalLive = lite.IsOn,
                    BackgroundLive = background.IsOn,
                    MinimalEconomy = save.IsOn
                });
                sessionComments = dm.IsOn;
                UpdateHiddenLive();
                SyncComments();
            }
        });
    }
    bool HandlePlayerKey(VirtualKey k)
    {
        if (!OnWatch)
            return false;
        if (k == VirtualKey.F11)
        {
            ToggleFullScreen();
            return true;
        }
        if (k == VirtualKey.J && now!.IsLive)
        {
            ToggleMinimal();
            return true;
        }
        if (k == VirtualKey.F)
        {
            ToggleTheater();
            return true;
        }
        return HandleFileKey(k);
    }
    Button? soundButton;
    void RefreshSound()
    {
        bool quiet = web?.IsQuiet ?? (media is not { IsMuted: false, Volume: > 0 });
        if (soundButton != null)
        {
            if (soundButton.Tag as bool? != quiet)
            {
                soundButton.Tag = quiet;
                soundButton.Content = Icon(quiet ? "VolumeX" : "Volume2", White, 17);
                Help(soundButton, (quiet ? "取消静音  " : "静音  ") + KeyFor(VirtualKey.M));
            }
            soundButton.IsEnabled = web?.SoundReady == true || media != null;
        }
        RefreshWebTransport();
    }
    void ToggleSound()
    {
        if (web is { } current)
            Safe(async () =>
            {
                if (!await current.ToggleSoundAsync() && current == web)
                    Toast("声音控制尚未就绪，请点击播放器音量按钮");
            });
        else
            transport?.Mute();
    }
    bool HandleFileKey(VirtualKey k)
    {
        if (k == VirtualKey.Space && web != null)
        {
            ToggleWebPlayback();
            return true;
        }
        if (k == VirtualKey.M && web != null)
        {
            ToggleSound();
            return true;
        }
        if (web is { Duration: > 0 } host && k is VirtualKey.Left or VirtualKey.Right)
        {
            SeekVideo(host.Position + (k == VirtualKey.Left ? -prefs.SeekSeconds : prefs.SeekSeconds));
            return true;
        }
        if (media == null || transport == null)
            return false;
        switch (k)
        {
            case VirtualKey.Space:
                transport.Toggle();
                return true;
            case VirtualKey.Left:
            case VirtualKey.Right:
                if (media.PlaybackSession.CanSeek)
                {
                    var pos = media.PlaybackSession.Position.TotalSeconds + (k == VirtualKey.Left ? -prefs.SeekSeconds : prefs.SeekSeconds);
                    SeekVideo(pos);
                }
                return true;
            case VirtualKey.M:
                transport.Mute();
                return true;
            default:
                return false;
        }
    }
    void UnmountNative()
    {
        if (nativeComments?.Layer.Parent is Panel comments) comments.Children.Remove(nativeComments.Layer);
        if (nativeView?.Parent is Panel panel)
            panel.Children.Remove(nativeView);
        if (transport?.Layer.Parent is Panel overlay)
            overlay.Children.Remove(transport.Layer);
    }
    void MountNative()
    {
        if (nativeView == null)
            return;
        var target = miniMode ? mini?.Surface : screen;
        if (target == null || ReferenceEquals(nativeView.Parent, target))
            return;
        UnmountNative();
        target.Children.Clear();
        target.Add(nativeView);
        if (nativeComments != null) target.Add(nativeComments.Layer);
        if (transport != null)
        {
            target.Add(transport.Layer);
            transport.Wake();
        }
    }
    void RefreshVideoBounds()
    {
        if (!closing && screenPopup?.IsOpen == true)
            PositionScreenControls();
        if (closing || now == null)
            return;
        if (web == null)
        {
            UpdatePointerWatch();
            return;
        }
        UpdateWebMemory();
        var host = miniMode ? mini?.Surface : screen;
        var window = miniMode ? (Window?)mini : this;
        if (window == null || host == null || host.XamlRoot == null || !host.IsLoaded)
            return;
        var hwnd = WindowNative.GetWindowHandle(window);
        try
        {
            var location = host.TransformToVisual(window.Content).TransformPoint(new Point(0, 0));
            double scale = host.XamlRoot.RasterizationScale;
            var rectangle = new Rect(Math.Round(location.X * scale), Math.Round(location.Y * scale),
                Math.Round(host.ActualWidth * scale), Math.Round(Math.Max(0, host.ActualHeight - (now.IsLive ? 0 : 2)) * scale));
            // The website needs a real viewport to initialize playback. A
            // visible page is not itself evidence that a video is ready.
            bool show = (miniMode || !modal) && host.Visibility == Visibility.Visible;
            web.Arrange(hwnd, rectangle, show);
            UpdatePointerWatch();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            App.Log(e);
            if (miniMode)
                DispatcherQueue.TryEnqueue(() => { if (miniMode) { RestoreMain(); Toast("小窗切换失败，已回到主窗口。"); } });
        }
    }
}
