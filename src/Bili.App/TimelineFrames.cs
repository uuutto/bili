using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Media.Editing;
using Windows.Storage;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    StorageFile? previewFile;
    MediaComposition? composition;
    VideoShots? shots;
    string sheetUrl = "";
    BitmapImage? sheet;
    Popup? previewPopup;
    CancellationTokenSource? previewDelay;
    readonly SemaphoreSlim frameGate = new(1);
    bool shotsUnavailable;
    DispatcherTimer? previewExpiry;

    void CancelFrameExpiry()
    {
        if (previewExpiry == null) return;
        previewExpiry.Stop();
        previewExpiry.Tick -= ExpireImages;
        previewExpiry = null;
    }
    void ExpireImages(object? sender, object args)
    {
        CancelFrameExpiry();
        ReleaseFrameImages();
    }

    void ReleaseFrames()
    {
        HideFrame();
        CancelFrameExpiry();
        previewFile = null;
        shots = null;
        shotsUnavailable = false;
        ReleaseFrameImages();
    }
    void ReleaseFrameImages()
    {
        sheet = null;
        sheetUrl = "";
        composition = null;
    }
    void HideFrame()
    {
        if (previewDelay != null && !closing)
        {
            CancelFrameExpiry();
            previewExpiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            previewExpiry.Tick += ExpireImages;
            previewExpiry.Start();
        }
        previewDelay?.Cancel();
        previewDelay?.Dispose();
        previewDelay = null;
        if (previewPopup != null)
        {
            previewPopup.IsOpen = false;
            previewPopup.Child = null;
            previewPopup = null;
        }
    }
    void PreviewFrame(double ratio, double seconds)
    {
        if (now == null || !prefs.SeekPreview || memoryTight || now.IsLive || shotsUnavailable ||
            playerWork == null || web?.PromptVisible == true || screenPopup?.IsOpen != true) return;
        CancelFrameExpiry();
        previewDelay?.Cancel();
        previewDelay?.Dispose();
        previewDelay = CancellationTokenSource.CreateLinkedTokenSource(playerWork.Token);
        _ = ReadFrame(now, ratio, seconds, previewDelay.Token, playerWork.Token);
    }

    async Task ReadFrame(Item item, double ratio, double seconds, CancellationToken hover, CancellationToken playback)
    {
        try
        {
            await Task.Delay(sheet == null ? 125 : 28, hover);
            await frameGate.WaitAsync(hover);
            try
            {
                BitmapImage bitmap;
                int x = 0, y = 0, columns = 1;
                if (previewFile is { } file)
                {
                    if (composition == null)
                    {
                        var clip = await MediaClip.CreateFromFileAsync(file);
                        playback.ThrowIfCancellationRequested();
                        composition = new MediaComposition();
                        composition.Clips.Add(clip);
                    }
                    hover.ThrowIfCancellationRequested();
                    var at = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, composition.Duration.TotalSeconds - .08)));
                    using var frame = await composition.GetThumbnailAsync(at, 160, 90, VideoFramePrecision.NearestKeyFrame);
                    hover.ThrowIfCancellationRequested();
                    bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(frame);
                }
                else
                {
                    if ((web == null && nativeStream == null) || shotsUnavailable) return;
                    if (shots == null)
                    {
                        var data = await catalog.ShotsAsync(item, playback);
                        playback.ThrowIfCancellationRequested();
                        shots = data;
                        if (shots == null) { shotsUnavailable = true; return; }
                    }
                    hover.ThrowIfCancellationRequested();
                    var tile = shots.Frame(seconds);
                    (x, y, columns) = (tile.Column, tile.Row, tile.Columns);
                    if (sheet == null || sheetUrl != tile.Url)
                    {
                        var data = await covers.OriginalAsync(tile.Url, playback);
                        playback.ThrowIfCancellationRequested();
                        var decoded = await Decode(data.Bytes, 160 * columns);
                        playback.ThrowIfCancellationRequested();
                        sheet = decoded;
                        sheetUrl = tile.Url;
                    }
                    bitmap = sheet;
                }
                if (!hover.IsCancellationRequested && !memoryTight && screenPopup?.IsOpen == true &&
                    web?.PromptVisible != true && now?.PartKey == item.PartKey)
                    ShowFrame(bitmap, ratio, seconds, x, y, columns);
            }
            finally
            {
                if (memoryTight || previewDelay == null && previewExpiry == null) ReleaseFrameImages();
                frameGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A missing public sheet or unsupported local decoder leaves the
            // timestamp usable. Do not repeat a failing lookup on every move.
            if (!playback.IsCancellationRequested)
            {
                shotsUnavailable = true;
                HideFrame();
#if BILI_QA
                LogTest("Preview unavailable " + ex.GetType().Name + " " + ex.HResult);
#endif
            }
        }
    }

    void ShowFrame(BitmapImage bitmap, double ratio, double seconds, int x, int y, int columns)
    {
        if (deck == null || screenPopup == null || bitmap.PixelWidth <= 0) return;
        double width = miniCompact ? 96 : 160, height = width * 9 / 16;
        double sheetHeight = width * columns * bitmap.PixelHeight / bitmap.PixelWidth;
        if (y * height >= sheetHeight) return;
        var canvas = new Canvas { Width = width, Height = height, IsHitTestVisible = false,
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, width, height) } };
        var image = new Image { Source = bitmap, Width = width * columns, Height = sheetHeight, Stretch = Stretch.Fill };
        AutomationProperties.SetName(image, "进度预览");
        Canvas.SetLeft(image, -x * width);
        Canvas.SetTop(image, -y * height);
        canvas.Children.Add(image);
        var panel = Matrix();
        panel.Width = width;
        panel.Height = height;
        panel.Background = Black;
        panel.CornerRadius = new CornerRadius(8);
        panel.IsHitTestVisible = false;
        panel.Add(canvas);
        var stamp = Text(Display.Duration((int)seconds), 11, White, true);
        panel.Add(new Border { Background = Paint("000000", 188), CornerRadius = new CornerRadius(4),
            Padding = Inset(5, 1), Margin = new Thickness(4), HorizontalAlignment = Horizontal.Center,
            VerticalAlignment = Vertical.Bottom, Child = stamp });
        previewPopup ??= new Popup { XamlRoot = screenPopup.XamlRoot, ShouldConstrainToRootBounds = false,
            IsLightDismissEnabled = false, IsHitTestVisible = false };
        double w = deck.Root.ActualWidth;
        previewPopup.HorizontalOffset = screenPopup.HorizontalOffset + Math.Clamp(16 + (w - 32) * ratio - width / 2, 0, Math.Max(0, w - width));
        previewPopup.VerticalOffset = Math.Max(0, screenPopup.VerticalOffset - height - 6);
        previewPopup.Child = panel;
        previewPopup.IsOpen = true;
    }
}
