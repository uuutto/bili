namespace Bili.Desktop;

internal sealed partial class Shell
{
    readonly PlaybackQueue playQueue = new();
    readonly Button queueEntry = Btn("ListVideo", null, fg: Accent, bg: Mark, tip: "播放队列  Q");
    bool endPending;

    void PersistQueue()
    {
        if (!prefs.RememberQueue) return;
        try { db.SaveQueue(playQueue.Items); }
        catch (Exception error)
        {
            App.Log(error);
            Toast("暂时无法保存队列，本次仍可继续播放");
        }
    }

    void UpdateQueueEntry()
    {
        if (nextTarget != null && Upcoming()?.PartKey != nextTarget)
            CancelNext();
        deck?.SetQueue(playQueue.Count > 0, Upcoming(true));
        queueEntry.Visible(playQueue.Count > 0);
        if (playQueue.Count > 0)
        {
            queueEntry.Content = Label("ListVideo", width > 820 ? playQueue.Count.ToString() : null, Accent, 13, true, 17);
            Help(queueEntry, $"播放队列 · {playQueue.Count} 条  Q");
        }
        ScheduleInputRegions();
    }
    void QueueVideo(Item item, bool first)
    {
        if (item.PartKey == now?.PartKey)
        {
            Toast("当前正在播放这一条");
            return;
        }
        if (!playQueue.Put(item, first))
        {
            Toast(playQueue.Count >= 300 ? "队列已满，请先移除部分视频" : "已在播放队列中");
            return;
        }
        UpdateQueueEntry();
        Toast(first ? "已设为下一条播放" : $"已加入播放队列 · {playQueue.Count} 条");
    }

    Item? Upcoming(bool manual = false)
    {
        if (now == null) return playQueue.Items.FirstOrDefault();
        if (playQueue.Next(now, manual || prefs.AutoParts) is { } explicitNext)
            return explicitNext;
        if (laterSource is not { } source || !manual && !(source.Group == null ? prefs.AutoLater : prefs.AutoCollections) ||
            source.Profile != null && (!HasProfile || account?.Profile != source.Profile)) return null;
        return PlaybackPolicy.After(source.Items, now);
    }

    void AdvancePlayback(bool manual)
    {
        if (closing || modal || now == null)
            return;
        if (Upcoming(manual) is not { } item)
        {
            if (manual)
                Toast("队列中没有下一条");
            return;
        }
        var source = playQueue.Count == 0 ? laterSource : null;
        int progress = item.Key != now.Key && prefs.ResumePlayback ? source?.Positions.GetValueOrDefault(item.Key) ?? 0 : 0;
        OpenItem(item, progress > 0 ? progress : null, keepWindow: true, later: source);
    }

    async Task ShowQueue()
    {
        if (closing || modal)
            return;
        if (playQueue.Count == 0)
        {
            Toast("右键视频卡片，选择「加入播放队列」");
            return;
        }
        if (miniMode)
        {
            if (IsPlayerFullScreen)
                SetFullScreen(false);
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
            Activate();
        }
        var list = new ListView
        {
            CanReorderItems = true,
            CanDragItems = true,
            AllowDrop = true,
            MaxHeight = 370,
            MinWidth = 290,
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalContentAlignment = Horizontal.Stretch
        };
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, Horizontal.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(5, 2, 4, 2)));
        list.ItemContainerStyle = style;
        AutomationProperties.SetName(list, "播放队列 · 可拖动调整顺序");
        var count = Text("", 13, Subtle);
        var clear = Btn("Trash2", "清空队列", fg: Subtle, size: 13, icon: 15);
        void UpdateCount()
        {
            count.Text = playQueue.Count == 0 ? "队列已经清空" : $"接下来 · {playQueue.Count} 条";
            clear.IsEnabled = playQueue.Count > 0;
            if (currentDialog != null)
                currentDialog.IsPrimaryButtonEnabled = playQueue.Count > 0;
            UpdateQueueEntry();
        }
        // Native ListView reorders the row hosts. Create controls only for
        // realized rows, including rows recycled back into view after scrolling.
        void Populate(Grid row, Item item)
        {
            if (row.Children.Count != 0)
                return;
            row.ColumnSpacing = 5;
            row.Padding = Inset(0, 4);
            row.Add(Icon("Menu", Quiet, 15));
            var byline = item.Parts.Length > 1 || item.Page > 1 ? $"P{item.Page}   ·   {item.Parts.FirstOrDefault(p => p.Number == item.Page)?.Title ?? item.Author}" :
                item.Author != "" ? item.Author : "视频";
            var line = Stack(2, false, Text(item.Title, 14, Body, true), Text(ClipText(byline, 48), 12, Subtle));
            line.Margin = Inset(6, 2);
            row.Add(line, 1);
            var first = Btn("ArrowLeft", null, () =>
            {
                if (playQueue.Put(item, true))
                    Fill(0);
            }, Accent, tip: "移到最前", icon: 16);
            ((FrameworkElement)first.Content).Rotation = 90;
            ((FrameworkElement)first.Content).CenterPoint = new System.Numerics.Vector3(8, 8, 0);
            first.IsEnabled = playQueue.Items.FirstOrDefault() != item;
            row.Add(first, 2);
            row.Add(Btn("X", null, () =>
            {
                int position = list.SelectedIndex;
                playQueue.Remove(item);
                Fill(position);
            }, Subtle, tip: "从播放队列中移除", icon: 16), 3);
            AutomationProperties.SetName(row, item.Title + " " + byline);
        }
        void Fill(int index)
        {
            list.Items.Clear();
            foreach (var item in playQueue.Items)
            {
                var row = Matrix("a * a a", "a");
                row.Tag = item;
                row.MinHeight = 50;
                row.Loaded += (_, _) => Populate(row, item);
                // WinUI can recycle the initially selected container and
                // deliver its old Unloaded after the row has been remounted.
                row.Unloaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!row.IsLoaded)
                        row.Children.Clear();
                });
                list.Items.Add(row);
            }
            list.SelectedIndex = list.Items.Count == 0 ? -1 : Math.Clamp(index, 0, list.Items.Count - 1);
            UpdateCount();
        }
        list.DragItemsCompleted += (_, _) =>
        {
            var order = list.Items.OfType<Grid>().Select(row => row.Tag).OfType<Item>().ToArray();
            if (!playQueue.ApplyOrder(order))
            {
                Fill(0);
                return;
            }
            for (int i = 0; i < order.Length; i++)
                if (list.Items[i] is Grid row && row.Children.Count > 2 && row.Children[2] is Button b)
                    b.IsEnabled = i != 0;
            UpdateCount();
        };
        clear.Click += (_, _) => { playQueue.Clear(); Fill(0); };
        var intro = Text(prefs.RememberQueue ? "拖动调整顺序。下次启动会恢复未播放的队列。" :
            "拖动调整顺序。可在设置中开启「记住播放队列」。", 13, Subtle, false, 2);
        var box = Stack(8, false, Split(count, clear), list, intro);
        box.Width = Math.Clamp(root.ActualWidth - 128, 310, 438);
        Fill(0);
        if (await Dialog("播放队列", box, "播放选中项", "关闭") == ContentDialogResult.Primary &&
            list.SelectedItem is Grid { Tag: Item selected })
            OpenItem(selected, keepWindow: now != null);
    }
}
