namespace Bili.Desktop;

internal sealed partial class Shell
{
    Border? continueHost;
    Button? continuePlay, continueMore;
    int continueRevision;

    void HideContinue()
    {
        continueRevision++;
        continuePlay = continueMore = null;
        if (continueHost != null) continueHost.Child = null;
    }

    void RefreshContinue()
    {
        HideContinue();
        if (closing || now != null || !prefs.ShowContinue || !prefs.StoreHistory || !prefs.ResumePlayback ||
            continueHost == null || route != PageId.Home || List.Query != "" || List.TopicIndex != 0) return;
        int revision = continueRevision;
        Safe(async () =>
        {
            List<ResumeEntry> entries;
            try { entries = await Task.Run(db.ResumeItems); }
            catch (ObjectDisposedException) when (closing) { return; }
            if (closing || revision != continueRevision || entries.Count == 0 || continueHost == null) return;
            var latest = entries[0];
            var item = latest.Media;
            var play = continuePlay = Btn(null, null, () => OpenItem(item, latest.Seconds), bg: Soft,
                tip: $"继续观看 · {ResumeTitle(item)} · {Display.Duration(latest.Seconds)}");
            play.Height = 44;
            play.HorizontalAlignment = Horizontal.Stretch;
            play.HorizontalContentAlignment = Horizontal.Stretch;
            play.Padding = Inset(14, 0);
            var row = Matrix("a * a a", "a");
            row.ColumnSpacing = 14;
            row.Add(Label("Play", "继续观看", Accent, 14, true, 15, true));
            row.Add(Text(ResumeTitle(item), 14, Body, true), 1);
            var progress = row.Add(ProgressLine(latest, 96), 2);
            var time = row.Add(Text(Stamp(latest), 12, Subtle), 3);
            row.SizeChanged += (_, e) =>
            {
                progress.Visible(e.NewSize.Width >= 540 && item.Duration > 0);
                time.Text = e.NewSize.Width > 410 ? Stamp(latest) : Display.Duration(latest.Seconds);
            };
            play.Content = row;
            BindPlayerIntent(play, item);
            var wrap = Matrix("* a", "a");
            wrap.Margin = new Thickness(0, 12, 0, 0);
            wrap.ColumnSpacing = 6;
            wrap.Add(play);
            if (entries.Count > 1)
            {
                continueMore = Btn("History", entries.Count.ToString(), () => Safe(() => PickResume(entries)),
                    Subtle, Soft, $"查看最近 {entries.Count} 条未看完的视频", 13, 16);
                continueMore.Height = 44;
                wrap.Add(continueMore, 1);
            }
            continueHost.Child = wrap;
        });
    }

    static string ResumeTitle(Item item) => item.Page > 1 || item.Parts.Length > 1
        ? $"P{item.Page}  ·  {item.Title}" : item.Title;
    static string Stamp(ResumeEntry entry) => Display.Duration(entry.Seconds) +
        (entry.Media.Duration > 0 ? " / " + Display.Duration(entry.Media.Duration) : "");
    static FrameworkElement ProgressLine(ResumeEntry entry, double width)
    {
        var track = Matrix();
        track.Width = width;
        track.Height = 4;
        track.VerticalAlignment = Vertical.Center;
        track.Add(PanelOf(new Grid(), Line, 2));
        var fill = track.Add(PanelOf(new Grid(), Accent, 2));
        fill.HorizontalAlignment = Horizontal.Left;
        fill.Width = width * Math.Clamp(entry.Seconds / (double)Math.Max(1, entry.Media.Duration), 0, 1);
        track.Visible(entry.Media.Duration > 0);
        return track;
    }

    async Task PickResume(IReadOnlyList<ResumeEntry> entries)
    {
        if (closing || modal || now != null) return;
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 362 };
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, Horizontal.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(14, 9, 12, 9)));
        list.ItemContainerStyle = style;
        AutomationProperties.SetName(list, "本机未看完的视频");
        foreach (var entry in entries)
        {
            var item = entry.Media;
            var row = Matrix("* a", "a");
            row.ColumnSpacing = 12;
            string source = item.Kind == MediaKind.File ? "本机视频" : item.Author;
            row.Add(Stack(4, false, Text(ResumeTitle(item), 14, Body, true), Text(source, 12, Subtle)));
            var clock = Stack(7, false, Text(Stamp(entry), 12, Subtle), ProgressLine(entry, 92));
            clock.VerticalAlignment = Vertical.Center;
            row.Add(clock, 1);
            AutomationProperties.SetName(row, ResumeTitle(item) + " " + Stamp(entry));
            list.Items.Add(row);
        }
        list.SelectedIndex = 0;
        var content = Stack(12, false, Text("按本机观看时间排序，最多显示 12 条。", 13, Subtle), list);
        content.Width = Math.Clamp(root.ActualWidth - 128, 304, 430);
        if (await Dialog("继续观看", content, "继续播放", preferSave: true) == ContentDialogResult.Primary &&
            list.SelectedIndex >= 0 && now == null)
        {
            var selected = entries[list.SelectedIndex];
            OpenItem(selected.Media, selected.Seconds);
        }
    }
}
