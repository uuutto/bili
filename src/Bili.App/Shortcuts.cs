namespace Bili.Desktop;

internal sealed partial class Shell
{
    static readonly string[] KeyLabels = ["快退", "快进", "提高音量", "降低音量", "静音", "弹幕", "减速", "加速", "下一条", "桌面小窗", "专注模式", "直播极简"];
    internal static string KeyName(int code) => code switch
    {
        37 => "←", 38 => "↑", 39 => "→", 40 => "↓", _ => ((char)code).ToString()
    };
    string KeyFor(VirtualKey action) => KeyName(PlaybackKeys.Binding(prefs.ShortcutKeys, (int)action));

    async Task EditShortcuts()
    {
        var draft = prefs.ShortcutKeys;
        var codes = Enumerable.Range(37, 54).Where(PlaybackKeys.Allowed).ToArray();
        var labels = codes.Select(KeyName).ToArray();
        var picks = new List<ComboBox>();
        var grid = Matrix("* a 24 * a", "a a a a a a");
        grid.RowSpacing = 9;
        var steps = new ComboBox { ItemsSource = PlaybackKeys.Steps.Select(i => $"{i} 秒").ToArray(),
            SelectedIndex = PlaybackKeys.Steps.ToList().IndexOf(prefs.SeekSeconds), MinWidth = 92 };
        AutomationProperties.SetName(steps, "快进和快退时长");
        var note = Text("选择已占用的按键会交换两个操作。", 13, Subtle, false, 0);
        bool updating = false;
        void Sync()
        {
            updating = true;
            for (int i = 0; i < picks.Count; i++)
                picks[i].SelectedIndex = Array.IndexOf(codes, draft[i]);
            updating = false;
        }
        for (int i = 0; i < KeyLabels.Length; i++)
        {
            int slot = i, col = i % 2 * 3;
            var label = grid.Add(Text(KeyLabels[i], 14, Body), col, i / 2);
            label.VerticalAlignment = Vertical.Center;
            var pick = grid.Add(new ComboBox { ItemsSource = labels, Width = 76, MinWidth = 72 }, col + 1, i / 2);
            AutomationProperties.SetName(pick, KeyLabels[i]);
            picks.Add(pick);
            pick.SelectionChanged += (_, _) =>
            {
                if (updating || pick.SelectedIndex < 0) return;
                int code = codes[pick.SelectedIndex];
                if (draft[slot] == code) return;
                int prior = Array.IndexOf(draft, code);
                draft = PlaybackKeys.Assign(draft, slot, code);
                Sync();
                note.Text = prior < 0 ? $"{KeyLabels[slot]}已设为 {KeyName(code)}" :
                    $"已交换「{KeyLabels[slot]}」和「{KeyLabels[prior]}」的按键";
            };
        }
        Sync();
        var footer = Matrix("* a", "a");
        footer.Add(Stack(10, true, Text("跳转时长", 14, Body), steps));
        footer.Add(Plain("Undo2", "恢复默认", () =>
        {
            draft = PlaybackKeys.Defaults;
            steps.SelectedIndex = 0;
            Sync();
            note.Text = "已恢复默认设置，保存后生效。";
        }), 1);
        var content = Stack(14, false, note, grid, Rule(), footer,
            Text("空格 暂停或继续    ·    F11 全屏    ·    Esc 返回\nQ 队列    ·    B 站内控件    ·    小窗内 T 置顶、S 切换尺寸", 12, Subtle, false, 0));
        content.Width = Math.Clamp(root.ActualWidth - 90, 320, 390);
        if (await Dialog("播放快捷键", content, "保存", preferSave: true) != ContentDialogResult.Primary || steps.SelectedIndex < 0) return;
        SetPreference(prefs with { ShortcutKeys = draft, SeekSeconds = PlaybackKeys.Steps[steps.SelectedIndex] });
        Help(backInMini, "还原正在播放的小窗  " + KeyFor(VirtualKey.P));
        mini?.RestoreHint(KeyFor(VirtualKey.P));
        if (web != null) web.Options = prefs;
        if (shownStream) AttachPlayerBar();
        Toast("播放快捷键已保存");
    }

    internal static bool Modified => ControlDown || MenuDown ||
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    bool PlaybackShortcut(VirtualKey physical, bool repeat)
    {
        if (closing || modal || now == null || web?.PromptVisible == true || Modified) return false;
        var key = PlaybackKeys.Allowed((int)physical)
            ? (VirtualKey)PlaybackKeys.Resolve(prefs.ShortcutKeys, (int)physical) : physical;
        if (repeat && key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return false;
        switch (key)
        {
            case VirtualKey.Space: BeginSpace(); break;
            case VirtualKey.P: ToggleMini(); break;
            case VirtualKey.M: ToggleSound(); break;
            case VirtualKey.Q: Safe(ShowQueue); break;
            case VirtualKey.B when web != null: Safe(() => ShowNativeSiteControls(!siteControls)); break;
            case VirtualKey.T when miniMode: SetPinned(!prefs.Pin); break;
            case VirtualKey.S when miniMode: mini?.CycleSize(); break;
            case VirtualKey.F11: ToggleFullScreen(); break;
            case VirtualKey.Escape when IsPlayerFullScreen: ToggleFullScreen(); break;
            case VirtualKey.Escape when miniMode: RestoreMain(); break;
            case VirtualKey.Escape: Back(); break;
            case VirtualKey.Up:
            case VirtualKey.Down:
                int delta = key == VirtualKey.Up ? 120 : -120;
                if (web is { SoundReady: true } current) AdjustWebVolume(current, delta);
                else transport?.AdjustVolume(delta);
                ShowScreenControls();
                break;
            case VirtualKey.D when web != null || nativeStream != null: Safe(ToggleComments); break;
            case VirtualKey.N when !now.IsLive: AdvancePlayback(true); break;
            case VirtualKey.U:
            case VirtualKey.I:
                if (now.IsLive || spacePressed || mousePressed) return false;
                int index = Array.IndexOf(PlaybackRates, prefs.Speed) + (key == VirtualKey.I ? 1 : -1);
                if (index >= 0 && index < PlaybackRates.Length) Safe(() => ApplyRate(PlaybackRates[index]));
                break;
            case VirtualKey.Left:
            case VirtualKey.Right:
                return !now.IsLive && HandleFileKey(key);
            default: return HandlePlayerKey(key);
        }
        return true;
    }
}
