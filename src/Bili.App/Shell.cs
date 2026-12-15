using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Windows.UI.ViewManagement;
using Windows.UI.Core;
using Windows.ApplicationModel.DataTransfer;

namespace Bili.Desktop;

internal sealed partial class Shell : Window
{
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr handle);
    readonly HttpClient http = Catalog.CreateHttp();
    readonly Catalog catalog;
    readonly LocalStore db;
    readonly CacheQueue cache;
    readonly CoverService covers;
    readonly UISettings system = new();
    readonly CancellationTokenSource lifetime = new();
    Preferences prefs;
    readonly Grid root = Matrix("184 *", "74 *");
    readonly Border side = new();
    readonly Grid top = Matrix("a * a a 145");
    readonly Grid drag = new() { Background = Clear };
    Border? searchSurface;
    bool regionsPending;
    readonly Border pageHost = new() { HorizontalAlignment = Horizontal.Stretch, VerticalAlignment = Vertical.Stretch };
    readonly Border playHost = new() { HorizontalAlignment = Horizontal.Stretch, VerticalAlignment = Vertical.Stretch };
    readonly TextBox search = new();
    readonly Grid searchBox = Matrix("a * a");
    readonly Button collapse = Btn("PanelLeftClose", null, tip: "收起侧栏  Ctrl+B");
    readonly Button mood = Btn("Moon", null, tip: "切换明暗");
    readonly Button palette = Btn("Palette", null, tip: "外观和侧栏  Ctrl+,");
    readonly Button shield = Btn("ShieldCheck", null, tip: "过滤记录");
    readonly Button backInMini = Btn("PictureInPicture2", null, tip: "还原正在播放的小窗  P");
    readonly TextBlock toastText = Text("", 14, White, true, 3);
    readonly Border toast;
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.8) };
    readonly List<(PageId Id, string Title, string Icon)> primaryNav = [
        (PageId.Home,"发现","Compass"), (PageId.Dynamics,"动态","Rss"),
        (PageId.Popular,"热门","Flame"), (PageId.Ranking,"排行榜","Trophy"), (PageId.Live,"直播","Radio"),
        (PageId.Later,"稍后再看","Clock3"),(PageId.History,"播放历史","History"),(PageId.Cache,"离线缓存","Download")
    ];
    readonly List<(PageId Id, string Title, string Icon)> secondaryNav = [
        (PageId.Rules,"过滤规则","ShieldCheck"),(PageId.Settings,"设置","SlidersHorizontal")
    ];
    readonly Dictionary<PageId, BrowseState> pages = new();
    readonly Dictionary<PageId, Button> navButtons = new();
    PageId route;
    SidebarMode currentSidebar = (SidebarMode)(-1);
    bool closing, modal, ready;
    ContentDialog? currentDialog;
    double width = 1250, height = 790;
    IntPtr Handle => WindowNative.GetWindowHandle(this);
    double Scale => GetDpiForWindow(Handle) / 96d;
    bool Browsing => route is PageId.Home or PageId.Live or PageId.History or PageId.Later or PageId.Dynamics or PageId.Popular or PageId.Ranking;
    bool PublicVideos => route is PageId.Home or PageId.Popular or PageId.Ranking;
    PageId ruleSource = PageId.Home;
    bool OnWatch => now != null && !miniMode;
    bool FullView => OnWatch && (minimal || theater || windowFull);
    double AvailableWidth => Math.Max(290, width - (side.Visibility == Visibility.Visible ? side.Width : 0));
    public Shell(string data)
    {
        root.Loaded += MeasureStartup;
        db = new LocalStore(data);
        prefs = db.LoadPreferences();
        Help(backInMini, "还原正在播放的小窗  " + KeyFor(VirtualKey.P));
#if BILI_QA
        // These fixtures exercise the embedded website and its controller lifecycle.
        string? scenario = Environment.GetEnvironmentVariable("BILI_TEST_CASE");
        if ((UsingOfflinePlayer && scenario != "native-fallback") ||
            scenario is "stall" or "full-sample" or "timeline-sample" or "cold-open" or "warm-open" or "press-open" or "startup" or "startup-warm")
            prefs = prefs with { NativeVod = false };
        if (Environment.GetEnvironmentVariable("BILI_TEST_CASE") == "bench-eco")
            prefs = prefs with { Performance = PerformanceMode.Economy };
#endif
        Use(prefs, system);
        catalog = new Catalog(http);
        covers = new CoverService(http, db.ImageRoot);
        cache = new CacheQueue(db, http, () => prefs);
        route = prefs.StartLocal ? PageId.Later : PageId.Home;
        foreach (var id in Enum.GetValues<PageId>())
            pages[id] = new BrowseState();
        pages[PageId.Later].LocalOnly = prefs.StartLocal;
        Title = "bili";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "bili.ico"));
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)Math.Round(1270 * Scale), (int)(work.Width * .94)), h = Math.Min((int)Math.Round(842 * Scale), (int)(work.Height * .92));
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)Math.Min(work.Width, 570 * Scale);
            p.PreferredMinimumHeight = (int)Math.Min(work.Height, 450 * Scale);
        }
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        Content = root;
        root.Background = Paper;
        side.Background = Side;
        side.BorderBrush = Line;
        side.BorderThickness = new Thickness(0, 0, 1, 0);
        root.Add(side, 0, 0, 1, 2);
        root.Add(drag, 1);
        SetTitleBar(drag);
        root.Add(top, 1);
        root.Add(pageHost, 1, 1);
        root.Add(playHost, 1, 1);
        playHost.Visible(false);
        toast = PanelOf(toastText, Paint("131F21", 242), 10, Inset(18, 11));
        toast.HorizontalAlignment = Horizontal.Center;
        toast.VerticalAlignment = Vertical.Bottom;
        toast.MaxWidth = 480;
        toast.Margin = new Thickness(14, 0, 14, 28);
        toast.Visible(false);
        toast.IsHitTestVisible = false;
        toastTimer.Tick += (_, _) => { toast.Visible(false); toastTimer.Stop(); };
        root.Add(toast, 0, 0, 2, 2);
        if (prefs.RememberQueue)
            foreach (var item in db.LoadQueue()) playQueue.Put(item);
        playQueue.Changed += PersistQueue;
        SetupTop();
        UpdateAppearance();
        ResizeLayout();
        root.SizeChanged += (_, e) =>
        {
            width = e.NewSize.Width;
            height = e.NewSize.Height;
            ResizeLayout();
        };
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(KeyPress), true);
        root.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Space && spacePressed)
            {
                EndSpace();
                e.Handled = true;
            }
        }), true);
        Activated += (_, e) => WindowActivated(e.WindowActivationState);
        root.AllowDrop = true;
        root.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
                e.AcceptedOperation = DataPackageOperation.Copy;
        };
        root.Drop += async (_, e) =>
        {
            try
            {
                if (e.DataView.Contains(StandardDataFormats.StorageItems) &&
                    (await e.DataView.GetStorageItemsAsync()).FirstOrDefault() is Windows.Storage.StorageFile f)
                    OpenLocal(f.Path);
            }
            catch (Exception ex) { ShowError(ex); }
        };
        system.ColorValuesChanged += ColorChanged;
        cache.Changed += OnCacheChanged;
        memorySample.Tick += CheckBudget;
        CheckBudget(null, EventArgs.Empty);
        memorySample.Start();
        AppWindow.Closing += Closing;
        Activated += (_, _) => RefreshVideoBounds();
        AppWindow.Changed += (_, _) =>
        {
            if (!AppWindow.IsVisible || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
                DropStandby();
            WindowBudget();
            RefreshVideoBounds();
        };
    }

    void WindowActivated(WindowActivationState activation)
    {
        foreground = activation != WindowActivationState.Deactivated;
        if (!foreground) { CloseSuggestions(); CancelIntent(); }
        if (!foreground && automaticRefresh)
            CancelBrowse();
        if (!foreground)
            CancelSpace();
        if (!miniMode && !foreground)
        {
            ClosePoster();
            if (qualityFlyout == null && deck?.Choosing != true)
                ConcealBar();
        }
    }
    public void Start(string? command)
    {
        ready = true;
        _ = Task.Run(() => { try { covers.Trim(); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
        Navigate(route);
        SetRefreshMode();
        StartAccount();
#if BILI_QA
        if (Environment.GetEnvironmentVariable("BILI_QA") != null)
        {
            _ = RunTestsAsync();
            return;
        }
#endif
        if (string.IsNullOrWhiteSpace(command)) Safe(RecoverPlayback);
        else
        {
            db.SetRecovery(null);
            if (Path.IsPathFullyQualified(command) && File.Exists(command))
                OpenLocal(command);
            else if (Address.TryParse(command, false, out var link))
                OpenTarget(link);
        }
    }
    void SetupTop()
    {
        top.Margin = new Thickness(20, 5, 0, 0);
        top.ColumnSpacing = 12;
        top.Add(collapse);
        collapse.Click += (_, _) => ToggleSide();
        var glass = Icon("Search", Quiet, 18);
        glass.Margin = new Thickness(13, 0, 2, 0);
        searchBox.Add(glass);
        search.BorderThickness = new Thickness(0);
        search.Background = Clear;
        search.Foreground = Body;
        search.PlaceholderForeground = Subtle;
        search.FontSize = 14;
        search.PlaceholderText = "搜索视频、UP 主或输入 BV 号";
        search.Padding = new Thickness(8, 8, 6, 6);
        search.VerticalAlignment = Vertical.Center;
        search.CornerRadius = new CornerRadius(8);
        search.Resources["TextControlBackgroundFocused"] = Clear;
        search.Resources["TextControlBackgroundPointerOver"] = Clear;
        search.Resources["TextControlBorderBrushFocused"] = Clear;
        search.Resources["TextControlForegroundFocused"] = Body;
        search.Resources["TextControlButtonForeground"] = Quiet;
        AutomationProperties.SetName(search, "搜索和打开链接");
        search.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; RunSearch(); } };
        search.GotFocus += (_, _) => Suggest();
        search.LostFocus += (_, _) => CloseSuggestions();
        search.TextChanged += (_, _) => Suggest();
        searchBox.Add(search, 1);
        var key = PanelOf(Text("Ctrl K", 11, Subtle), Paper, 5, Inset(6, 3));
        key.Margin = new Thickness(0, 0, 10, 0);
        key.VerticalAlignment = Vertical.Center;
        key.IsHitTestVisible = false;
        searchBox.Add(key, 2);
        search.TextChanged += (_, _) => key.Visible(search.Text.Length == 0 && searchBox.ActualWidth > 300);
        searchBox.SizeChanged += (_, _) => key.Visible(search.Text.Length == 0 && searchBox.ActualWidth > 300);
        var surface = PanelOf(searchBox, Soft, 11);
        surface.HorizontalAlignment = Horizontal.Left;
        surface.VerticalAlignment = Vertical.Center;
        surface.Height = 42;
        surface.MaxWidth = 476;
        searchSurface = surface;
        foreach (var element in new FrameworkElement[] { surface, top, side, shield, queueEntry, backInMini, accountButton })
            element.SizeChanged += (_, _) => ScheduleInputRegions();
        top.SizeChanged += (_, _) => surface.Width = Math.Max(118, Math.Min(476, top.ColumnDefinitions[1].ActualWidth - (width > 980 ? 22 : 0)));
        top.Add(surface, 1);
        accountButton.Click += (_, _) => AccountClick(accountButton);
        queueEntry.Click += (_, _) => Safe(ShowQueue);
        UpdateQueueEntry();
        var tools = Stack(5, true, backInMini, queueEntry, shield, palette, mood, accountButton);
        tools.VerticalAlignment = Vertical.Center;
        top.Add(tools, 2);
        backInMini.Visible(false);
        backInMini.Click += (_, _) => ToggleMini();
        mood.Click += (_, _) => SetPreference(prefs with { Brightness = Dark ? Brightness.Light : Brightness.Dark }, true);
        palette.Click += (_, _) => AppearanceMenu(palette);
        shield.Click += (_, _) => { if (route == PageId.Live) SetPreference(prefs with { MinimalLive = !prefs.MinimalLive }); else Navigate(PageId.Rules); };
        UpdateTop();
    }
    void ColorChanged(UISettings settings, object args)
    {
        DispatcherQueue.TryEnqueue(() => { if (!closing) UpdateAppearance(); });
    }
    void ScheduleInputRegions()
    {
        if (closing || regionsPending)
            return;
        regionsPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            regionsPending = false;
            if (closing || !root.IsLoaded)
                return;
            if (!FullView && searchSurface != null)
            {
                double space = top.ColumnDefinitions[1].ActualWidth;
                if (space > 0)
                    searchSurface.Width = Math.Max(96, Math.Min(476, space - (width > 980 ? 22 : 0)));
            }
            root.UpdateLayout();
            var rects = new List<RectInt32>();
            void Include(FrameworkElement? element)
            {
                if (element is not { IsLoaded: true, Visibility: Visibility.Visible } || element.ActualWidth < 1)
                    return;
                var offset = element.TransformToVisual(root).TransformPoint(default);
                double s = root.XamlRoot.RasterizationScale;
                rects.Add(new RectInt32((int)Math.Floor(offset.X * s), (int)Math.Floor(offset.Y * s),
                    (int)Math.Ceiling(element.ActualWidth * s), (int)Math.Ceiling(element.ActualHeight * s)));
            }
            if (FullView && watchTools != null)
            {
                foreach (var e in watchTools.Children)
                    if (e is Button or StackPanel)
                        Include(e as FrameworkElement);
            }
            else
            {
                Include(collapse);
                Include(searchSurface);
                Include(shield);
                Include(backInMini);
                Include(queueEntry);
                Include(palette);
                Include(mood);
                Include(accountButton);
            }
            var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (rects.Count > 0)
                source.SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
        });
    }
    void UpdateAppearance()
    {
        Use(prefs, system);
        root.RequestedTheme = Mode;
        AppWindow.TitleBar.ButtonForegroundColor = Body.Color;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Mark.Color;
        AppWindow.TitleBar.ButtonHoverForegroundColor = Body.Color;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = Subtle.Color;
        mood.Content = Icon(Dark ? "Sun" : "Moon", Subtle, 18);
        palette.Content = Icon("Palette", Accent, 19);
        UpdateTop();
    }
    void SetPreference(Preferences value, bool appearance = false)
    {
        if (prefs.AutoCollections != value.AutoCollections || prefs.AutoLater != value.AutoLater || prefs.AutoParts != value.AutoParts || prefs.PrepareNext != value.PrepareNext)
            CancelNext();
        if (prefs.Performance != value.Performance)
        {
            DropStandby();
            DropMiniWindow();
        }
        bool rebuildNav = prefs.Glass != value.Glass || prefs.Performance != value.Performance || appearance;
        bool queueChanged = prefs.RememberQueue != value.RememberQueue;
        bool resumeChanged = prefs.ShowContinue != value.ShowContinue || prefs.StoreHistory != value.StoreHistory ||
            prefs.ResumePlayback != value.ResumePlayback;
        bool performanceChanged = prefs.Performance != value.Performance;
        prefs = value;
        if (performanceChanged) decodedCovers.Trim(DecodedBudget);
        db.Save(prefs);
        if (queueChanged)
        {
            if (prefs.RememberQueue) PersistQueue();
            else db.SaveQueue([]);
        }
        if (resumeChanged)
        {
            if (!prefs.StoreHistory || !prefs.ResumePlayback) db.SetRecovery(null);
            RefreshContinue();
        }
        if (appearance)
            UpdateAppearance();
        if (rebuildNav) RenderNav();
        ResizeLayout();
        UpdateTop();
    }
    void ToggleSide()
    {
        var fold = prefs.FoldTo is SidebarMode.Hidden ? SidebarMode.Hidden : SidebarMode.Compact;
        var next = width < 780
            ? (currentSidebar == SidebarMode.Hidden ? SidebarMode.Compact : SidebarMode.Hidden)
            : (currentSidebar == SidebarMode.Wide ? fold : SidebarMode.Wide);
        SetPreference(prefs with
        {
            Sidebar = next
        });
    }
    void UpdateTop()
    {
        bool live = route == PageId.Live;
        bool label = width > 1030;
        if (live)
        {
            shield.Content = Label(prefs.MinimalLive ? "Check" : "Minimize2", label ? (prefs.MinimalLive ? "默认极简已开" : "进房默认极简") : null, prefs.MinimalLive ? Accent : Subtle, 13, true, 17);
            Help(shield, prefs.MinimalLive ? "下次进入直播时使用常规模式" : "下次进入直播时直接使用极简模式");
        }
        else
        {
            int count = pages.GetValueOrDefault(ruleSource)?.Hidden.Count ?? 0;
            string msg = prefs.Filtering == FilterLevel.Off ? "过滤已关" : count > 0 ? $"已过滤 {count} 条" : "过滤规则";
            shield.Content = Label("ShieldCheck", label ? msg : null, count > 0 ? Accent : Subtle, 13, true, 18);
            Help(shield, msg);
        }
        ScheduleInputRegions();
        mood.Visible(width >= 790);
        shield.Visible(width >= 850);
        backInMini.Visible(miniMode);
        UpdateQueueEntry();
        RefreshBadge();
        search.PlaceholderText = AccountMode ? route switch
        {
            PageId.Live => "搜索已加载的关注主播",
            PageId.Dynamics => "搜索已加载的动态",
            _ => "搜索已加载的账号记录"
        } : route == PageId.Dynamics ? "搜索视频或输入 BV 号" : LibraryRoute ? "搜索本机记录" :
            live ? "搜索直播间、主播或输入房间号" : width < 870 ? "搜索或粘贴链接" : "搜索视频、UP 主或输入 BV 号";
    }

    void ResizeLayout()
    {
        bool full = FullView;
        var layout = full ? SidebarMode.Hidden : Preferences.Resolve(prefs.Sidebar, width);
        if (layout == SidebarMode.Wide && width < 780)
            layout = SidebarMode.Compact;
        if (layout != currentSidebar)
        {
            currentSidebar = layout;
            side.Visible(layout != SidebarMode.Hidden);
            side.Width = layout == SidebarMode.Wide ? 184 : layout == SidebarMode.Compact ? 72 : 0;
            root.ColumnDefinitions[0].Width = new GridLength(side.Width);
            RenderNav();
        }
        bool folding = layout == SidebarMode.Wide || width < 780 && layout == SidebarMode.Compact;
        string hint = folding ? "收起侧栏  Ctrl+B" : "展开侧栏  Ctrl+B";
        if (AutomationProperties.GetName(collapse) != hint || collapse.Tag == null)
        {
            collapse.Tag = folding;
            collapse.Content = Icon(folding ? "PanelLeftClose" : "PanelLeftOpen", Subtle, 19);
            Help(collapse, hint);
        }
        top.Visible(!full);
        drag.Visible(!full);
        root.RowDefinitions[0].Height = new GridLength(full ? 0 : 72);
        top.Margin = new Thickness(width >= 920 ? 22 : 8, 4, 0, 0);
        top.ColumnSpacing = width >= 920 ? 13 : 5;
        if (ready)
        {
            UpdateTop();
            ResizeFeed();
            ResizePlayer();
        }
    }
    void RenderNav()
    {
        bool wide = currentSidebar == SidebarMode.Wide;
        side.Background = prefs.Glass && prefs.Performance != PerformanceMode.Economy && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
            ? new AcrylicBrush { TintColor = Side.Color, TintOpacity = .78, FallbackColor = Side.Color } : Side;
        navButtons.Clear();
        var box = Matrix("*", "78 * a");
        box.Margin = Inset(wide ? 14 : 10, 0);
        var brand = Stack(11, true, MarkLogo(wide ? 35 : 31));
        brand.VerticalAlignment = Vertical.Center;
        if (wide)
        {
            var logo = Text("bili", 31, Body, true);
            logo.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
            logo.CharacterSpacing = -40;
            brand.Children.Add(logo);
            brand.Margin = new Thickness(12, 0, 0, 3);
        }
        else
            brand.HorizontalAlignment = Horizontal.Center;
        box.Add(brand);
        var nav = Stack(5);
        nav.Margin = new Thickness(0, 10, 0, 12);
        var bottom = Stack(4);
        bottom.Margin = new Thickness(0, 0, 0, 16);
        void LineButton(StackPanel p, (PageId Id, string Title, string Icon) link)
        {
            var b = Btn(link.Icon, wide ? link.Title : null, () => Navigate(link.Id), Subtle, Clear, wide ? null : link.Title, size: 15, icon: 19, strong: false);
            b.HorizontalAlignment = Horizontal.Stretch;
            b.HorizontalContentAlignment = wide ? Horizontal.Left : Horizontal.Center;
            b.Padding = wide ? new Thickness(14, 0, 8, 0) : new Thickness();
            b.Height = 44;
            if (wide && b.Content is StackPanel label)
                label.Spacing = 12;
            p.Children.Add(b);
            navButtons[link.Id] = b;
        }
        bool custom = prefs.NavOrder.Length > 0 || prefs.HiddenLinks.Length > 0;
        foreach (var page in OrderedLinks())
        {
            if (page != PageId.Home && prefs.HiddenLinks.Contains(page)) continue;
            var link = primaryNav.First(v => v.Id == page);
            if (!custom && link.Id == PageId.Later)
            {
                var group = wide ? (FrameworkElement)Text("我的", 12, Quiet, true) : Rule();
                group.Margin = wide ? new Thickness(14, 21, 0, 6) : new Thickness(10, 15, 10, 15);
                nav.Children.Add(group);
            }
            LineButton(nav, link);
        }
        foreach (var link in secondaryNav)
            LineButton(bottom, link);
        box.Add(Scroll(nav), 0, 1);
        box.Add(bottom, 0, 2);
        side.Child = box;
        RefreshNav();
    }
    void RefreshNav()
    {
        bool wide = currentSidebar == SidebarMode.Wide;
        foreach (var link in primaryNav.Concat(secondaryNav))
        {
            if (!navButtons.TryGetValue(link.Id, out var button))
                continue;
            bool selected = link.Id == route;
            var color = selected ? Accent : Subtle;
            button.Background = selected ? Mark : Clear;
            button.Content = Label(link.Icon, wide ? link.Title : null, color, 15, selected, 19);
            if (button.Content is StackPanel label)
                label.Spacing = 12;
            AutomationProperties.SetName(button, link.Title + (selected ? "，当前页面" : ""));
        }
    }
    void Toast(string message)
    {
        if (closing)
            return;
        toastText.Text = message;
        toast.Visible(true);
        toastTimer.Stop();
        toastTimer.Start();
    }
    void ShowError(Exception error)
    {
        if (closing || error is OperationCanceledException)
            return;
        if (error is not (CatalogError or InvalidDataException))
            App.Log(error);
        Toast(Reason(error));
    }
    async void Safe(Func<Task> action)
    {
        if (closing)
            return;
        try
        {
            await action();
        }
        catch (Exception error) { ShowError(error); }
    }
    static bool ControlDown => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
    static bool MenuDown => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);
    void KeyPress(object sender, KeyRoutedEventArgs e)
    {
        if (modal || closing || e.Handled && e.Key is VirtualKey.F11 or VirtualKey.Escape)
            return;
        if (suggestions != null && e.Key == VirtualKey.Escape)
        {
            CloseSuggestions();
            e.Handled = true;
            return;
        }
        if (mini?.PassThrough == true && e.Key == VirtualKey.P && ControlDown && MenuDown &&
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down))
        {
            mini.SetPassThrough(false);
            e.Handled = true;
            return;
        }
        var focus = FocusManager.GetFocusedElement(root.XamlRoot);
        var input = focus is TextBox or PasswordBox or NumberBox;
        if (focus is ComboBox or ComboBoxItem && e.Key != VirtualKey.Escape) return;
        if (focus is Slider && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down || e.Handled && e.Key == VirtualKey.Space)
            return;
        if (ControlDown && e.Key == VirtualKey.K && !FullView)
        {
            search.Focus(FocusState.Keyboard);
            search.SelectAll();
            e.Handled = true;
            return;
        }
        if (input && e.Key != VirtualKey.Escape)
            return;
        if (e.Key == VirtualKey.Escape && input)
        {
            collapse.Focus(FocusState.Keyboard);
            e.Handled = true;
            return;
        }
        if (ControlDown && e.Key == VirtualKey.B && !FullView)
            ToggleSide();
        else if (ControlDown && (int)e.Key == 188 && !FullView)
            AppearanceMenu(palette);
        else if (ControlDown && e.Key == VirtualKey.O)
            Safe(PickLocalAsync);
        else if (e.Key == VirtualKey.Escape || MenuDown && e.Key == VirtualKey.Left)
            Back();
        else if (now == null && !Modified && e.Key == VirtualKey.Q && !e.KeyStatus.WasKeyDown)
            Safe(ShowQueue);
        else if (!PlaybackShortcut(e.Key, e.KeyStatus.WasKeyDown))
            return;
        e.Handled = true;
    }
    void Back()
    {
        if (windowFull)
        {
            SetFullScreen(false);
            return;
        }
        if (FullView)
        {
            minimal = false;
            theater = false;
            SyncComments();
            RenderWatch();
            return;
        }
        if (OnWatch)
        {
            EndPlayback();
            return;
        }
        if (Browsing && pages[route].Query.Length > 0)
        {
            search.Text = "";
            RunSearch();
            return;
        }
        if (route != PageId.Home)
            Navigate(PageId.Home);
    }
    void Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        DispatcherQueue.TryEnqueue(() => _ = StopAsync());
    }
    async Task StopAsync()
    {
        if (closing)
            return;
        closing = true;
        try
        {
            memorySample.Stop();
            memorySample.Tick -= CheckBudget;
            SetRefreshMode();
            system.ColorValuesChanged -= ColorChanged;
            cache.Changed -= OnCacheChanged;
            CloseSuggestions();
            currentDialog?.Hide();
            loginWindow?.Cancel();
            libraryWindow?.Close();
            accountFlyout?.Hide();
            ClearDecodedCovers();
            lifetime.Cancel();
            CancelBrowse();
            DropStandby();
            EndPlayback(false);
            await EndNativeReports(true);
            // Disconnect the repeater while its dispatcher is still available.
            if (cards != null) cards.ItemsSource = null;
            pageHost.Child = null;
            cachePanel = null;
            await standby.DrainAsync();
            await FinishLibraryReadsAsync();
            toastTimer.Stop();
            if (accountOperation != null)
            {
                try
                {
                    await accountOperation.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException) { /* A pending profile is cleaned on the next launch. */ }
            }
            await cache.DisposeAsync();
            http.Dispose();
            db.Dispose();
        }
        catch (Exception failure) { App.Log(failure); }
        finally
        {
            AppWindow.Closing -= Closing;
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Close)) Close();

        }
    }
}
