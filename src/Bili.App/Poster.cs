using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bili.Desktop;

internal sealed partial class Shell
{
    // Only reference mounted thumbnails. Neither a decoded bitmap cache nor
    // a second network fetch is needed to show the selected card immediately.
    readonly Dictionary<string, WeakReference<Image>> loadedCovers = new(StringComparer.Ordinal);
    BitmapImage? poster;
    Popup? posterPopup;

    BitmapImage? GetThumbnail(string address) =>
        address.Length != 0 && loadedCovers.TryGetValue(address, out var entry) && entry.TryGetTarget(out var image)
            ? image.Source as BitmapImage : null;

    async Task ReadPosterAsync(string address, int seq, CancellationToken token)
    {
        if (poster != null || address.Length == 0)
            return;
        try
        {
            var bytes = await covers.TryReadPreviewAsync(address, token);
            if (bytes == null || token.IsCancellationRequested || shownStream || seq != generation)
                return;
            var bitmap = await Decode(bytes, 600);
            if (token.IsCancellationRequested || shownStream || seq != generation || poster != null)
                return;
            poster = bitmap;
            var picture = miniMode ? mini?.Surface : screen;
            if (picture != null)
                MessageContent(picture);
#if BILI_QA
            MarkOpen("cached cover ready");
#endif
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException) { }
    }
    void AddPoster(Grid surface)
    {
        if (poster == null)
            return;
        surface.Add(new Image { Source = poster, Stretch = Stretch.UniformToFill, IsHitTestVisible = false });
        surface.Add(new Border { Background = Paint("080D10", 128), IsHitTestVisible = false });
    }
    void ClosePoster()
    {
        if (posterPopup == null)
            return;
        posterPopup.IsOpen = false;
        posterPopup.Child = null;
        posterPopup = null;
    }
    void PresentPicture()
    {
        var picture = miniMode ? mini?.Surface : screen;
        var owner = miniMode ? (Window?)mini : this;
        picture?.Children.Clear();
        if (poster == null)
            return;
        try
        {
            if (FadeDuration == 0 || modal || closing || owner == null ||
                picture is not { IsLoaded: true, ActualWidth: > 80, ActualHeight: > 50, XamlRoot: { } xr })
                return;
            var origin = picture.TransformToVisual(owner.Content).TransformPoint(default);
            var cover = Matrix();
            cover.Background = Black;
            cover.IsHitTestVisible = false;
            cover.Width = picture.ActualWidth;
            cover.Height = picture.ActualHeight;
            cover.CornerRadius = picture.CornerRadius;
            AddPoster(cover);
            var popup = new Popup
            {
                XamlRoot = xr,
                IsHitTestVisible = false,
                HorizontalOffset = origin.X,
                VerticalOffset = origin.Y,
                Child = cover
            };
            posterPopup = popup;
            popup.IsOpen = true;
#if BILI_QA
            posterTransitions++;
#endif
            Fade(cover, 1, 0, FadeDuration, () => { if (posterPopup == popup) ClosePoster(); });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            ClosePoster();
        }
        finally { poster = null; }
    }
}
