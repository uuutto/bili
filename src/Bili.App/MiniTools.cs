using System.Runtime.InteropServices;
using System.Globalization;

namespace Bili.Desktop;

internal sealed partial class WebSurface
{
    internal async Task<double> AspectAsync()
    {
        string? result = await MediaScriptAsync("(()=>{const v=document.querySelector('video,bwp-video');return v?.videoWidth/v?.videoHeight})()");
        return double.TryParse(result, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    }
}

internal sealed partial class MiniPlayer
{
    const int Layered = 0x80000, Transparent = 0x20, RestoreKey = 0x4231;
    delegate nint Handler(nint hwnd, uint msg, nuint w, nint l, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint h, Handler proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint h, Handler proc, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint h, uint msg, nuint w, nint l);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetStyle(nint h, int index, int value);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint h, uint color, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(nint h, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint h, int id);
    [StructLayout(LayoutKind.Sequential)]
    struct DragRect { public int Left, Top, Right, Bottom; }

    Handler? handle;
    bool layeredByUs;
    public bool PassThrough { get; private set; }
    public int OpacityPercent { get; private set; } = 100;
    public double Aspect { get; private set; }
    public Action? InputChanged;
    string currentMonitor = "";
    readonly Dictionary<string, MiniBounds> placements = [];

    void BeginTools(Preferences prefs)
    {
        handle = OnWindow;
        if (!SetWindowSubclass(Hwnd, handle, 1, 0)) handle = null;
        foreach (var row in prefs.MiniScreens ?? [])
            if (!string.IsNullOrEmpty(row?.Monitor)) placements[row.Monitor] = row;
    }
    void EndTools()
    {
        if (PassThrough) UnregisterHotKey(Hwnd, RestoreKey);
        if (handle != null) RemoveWindowSubclass(Hwnd, handle, 1);
        InputChanged = null;
    }

    nint OnWindow(nint hwnd, uint msg, nuint w, nint l, nuint id, nuint data)
    {
        try
        {
            if (!goingAway && msg == 0x312 && w == RestoreKey && PassThrough)
            {
                SetPassThrough(false);
                return 0;
            }
            if (!goingAway && msg == 0x214 && Aspect > 0 && !FullScreen && l != 0)
            {
                var b = Marshal.PtrToStructure<DragRect>(l);
                double width = w is 3 or 6 ? (b.Bottom - b.Top) * Aspect : b.Right - b.Left;
                var size = Fit(Area, width, Aspect);
                if (w is 1 or 4 or 7) b.Left = b.Right - size.Width;
                else b.Right = b.Left + size.Width;
                if (w is 3 or 4 or 5) b.Top = b.Bottom - size.Height;
                else b.Bottom = b.Top + size.Height;
                Marshal.StructureToPtr(b, l, false);
                return 1;
            }
        }
        catch (Exception e) { App.Log(e); }
        return DefSubclassProc(hwnd, msg, w, l);
    }

    SizeInt32 Fit(RectInt32 area, double width, double aspect)
    {
        double min = Math.Max(224, 126 * aspect) * Scale;
        double max = Math.Min(area.Width, area.Height * aspect);
        int w = (int)Math.Round(Math.Min(Math.Max(min, width), max));
        return new(w, Math.Min(area.Height, (int)Math.Round(w / aspect)));
    }

    public bool MatchAspect(double aspect)
    {
        if (FullScreen || handle == null || !double.IsFinite(aspect) ||
            aspect != 0 && (aspect < .25 || aspect > 4)) return false;
        Aspect = aspect;
        if (aspect > 0)
        {
            var size = Fit(Area, AppWindow.Size.Width, aspect);
            preset = size.Width / Scale;
            height = size.Height / Scale;
            Place(Area, AppWindow.Position.X, AppWindow.Position.Y, false);
        }
        Save?.Invoke();
        return true;
    }

    public bool SetOpacity(int percent)
    {
        percent = Math.Clamp(percent, 30, 100);
        int style = WindowStyle(Hwnd, -20);
        if ((style & Layered) == 0 && (percent < 100 || PassThrough))
        {
            SetStyle(Hwnd, -20, style | Layered);
            layeredByUs = true;
        }
        if ((percent < 100 || PassThrough || layeredByUs) &&
            !SetLayeredWindowAttributes(Hwnd, 0, (byte)Math.Round(percent * 2.55), 2))
        {
            SetStyle(Hwnd, -20, style);
            return false;
        }
        if (percent == 100 && !PassThrough && layeredByUs)
        {
            SetStyle(Hwnd, -20, WindowStyle(Hwnd, -20) & ~Layered);
            layeredByUs = false;
        }
        OpacityPercent = percent;
        return true;
    }

    internal string InputFailure { get; private set; } = "";
    public bool SetPassThrough(bool enabled)
    {
        if (PassThrough == enabled) return true;
        if (enabled && (FullScreen || handle == null)) return false;
        if (enabled && !RegisterHotKey(Hwnd, RestoreKey, 0x4007, 0x50))
        {
            InputFailure = "hotkey " + Marshal.GetLastWin32Error();
            return false;
        }
        int style = WindowStyle(Hwnd, -20);
        PassThrough = enabled;
        if (enabled && !SetOpacity(OpacityPercent))
        {
            InputFailure = "opacity";
            PassThrough = false;
            UnregisterHotKey(Hwnd, RestoreKey);
            return false;
        }
        SetStyle(Hwnd, -20, enabled ? style | Layered | Transparent : style & ~Transparent);
        if (((WindowStyle(Hwnd, -20) & Transparent) != 0) != enabled)
        {
            InputFailure = "style";
            PassThrough = !enabled;
            if (enabled) { UnregisterHotKey(Hwnd, RestoreKey); SetOpacity(OpacityPercent); }
            return false;
        }
        if (!enabled)
        {
            UnregisterHotKey(Hwnd, RestoreKey);
            SetOpacity(OpacityPercent);
            if (AppWindow.IsVisible) idle.Start();
            Wake();
        }
        else { idle.Stop(); ControlsVisible(false); }
        InputChanged?.Invoke();
        return true;
    }

    void StoreScreen()
    {
        var area = Area;
        var p = AppWindow.Position;
        var s = AppWindow.Size;
        placements[DisplayName] = new(DisplayName, preset, height,
            Math.Clamp((p.X-area.X)/(double)Math.Max(1,area.Width-s.Width),0,1),
            Math.Clamp((p.Y-area.Y)/(double)Math.Max(1,area.Height-s.Height),0,1));
    }

    void DropOnScreen()
    {
        var target = DisplayName;
        SetMinimumSize();
        if (currentMonitor != target && placements.TryGetValue(target, out var bounds))
        {
            preset = bounds.Width;
            height = bounds.Height;
            var area = Area;
            Place(area, area.X + (int)((area.Width - preset * Scale) * bounds.X),
                area.Y + (int)((area.Height - height * Scale) * bounds.Y), false);
        }
        else Place(Area, AppWindow.Position.X, AppWindow.Position.Y, true);
        currentMonitor = target;
    }
}

internal sealed partial class Shell
{
    void AddMiniMenu(MenuFlyout fly, MiniPlayer target)
    {
        var opacity = new MenuFlyoutSubItem { Text = "小窗不透明度" };
        var aspect = new MenuFlyoutSubItem { Text = "小窗比例" };
        fly.Items.Add(opacity);
        fly.Items.Add(aspect);
        foreach (int percent in new[] {100, 90, 80, 70, 60, 50, 40, 30})
        {
            var option = new MenuFlyoutItem { Text = (target.OpacityPercent == percent ? "✓  " : "") + percent + "%" };
            option.Click += (_, _) =>
            {
                if (target != mini) return;
                if (!target.SetOpacity(percent)) Toast("当前窗口不支持透明度");
                else RememberMini();
            };
            opacity.Items.Add(option);
        }
        void Ratio(string name, double value)
        {
            var option = new MenuFlyoutItem { Text = name };
            option.Click += (_, _) => Safe(async () =>
            {
                int seq = generation;
                double ratio = value;
                if (value < 0)
                    ratio = web != null ? await web.AspectAsync() : media?.PlaybackSession is { NaturalVideoHeight: > 0 } session
                        ? (double)session.NaturalVideoWidth / session.NaturalVideoHeight : 0;
                if (target != mini || generation != seq) return;
                if (value < 0 && ratio <= 0 || !target.MatchAspect(ratio)) Toast("暂时无法锁定比例");
            });
            aspect.Items.Add(option);
        }
        Ratio("自由调整", 0);
        Ratio("锁定 16∶9", 16d / 9);
        Ratio("按当前视频比例锁定", -1);
        var input = new MenuFlyoutItem { Text = "鼠标穿透  ·  Ctrl+Alt+Shift+P 恢复" };
        input.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (target == mini && !target.SetPassThrough(true))
                Toast("无法启用鼠标穿透，请检查 Ctrl+Alt+Shift+P 是否被占用");
        });
        fly.Items.Add(input);
    }
}
