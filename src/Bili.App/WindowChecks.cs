#if BILI_QA
using System.Runtime.InteropServices;

namespace Bili.Desktop;

// Only used by isolated tests against this process's own empty guest window.
// No pixels are written to disk. Return coarse contrast counts only.
internal static class WindowChecks
{
    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public int X, Y, Right, Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPels, YPels;
        public uint Used, Important;
    }
    [DllImport("user32.dll")] static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint window, out Box box);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
    public static void RequestClose(SignInWindow window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != Environment.ProcessId || !PostMessage(hwnd, 0x10, 0, 0))
            throw new InvalidOperationException("Unable to close isolated test window");
    }
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref Header info, uint use, out nint data, nint section, uint offset);
    internal readonly record struct Sample(int Width, int Height, int Light, int Dark, int Edges, int Spread, int LightLeft, int LightRight)
    {
        public bool Pattern => Width >= 70 && Height >= 70 && Light >= 18 && Dark >= 18 && Edges > Height * 5;
        public override string ToString() => $"{Width}x{Height} light={Light}% dark={Dark}% edges={Edges} spread={Spread}";
    }

    public static async Task<Sample> Read(Window window, FrameworkElement element, Windows.Foundation.Rect? part = null)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var region = part ?? new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight);
        var raw = element.TransformToVisual(window.Content).TransformBounds(region);
        var scale = element.XamlRoot.RasterizationScale;
        var rect = new Windows.Foundation.Rect(raw.X * scale, raw.Y * scale, raw.Width * scale, raw.Height * scale);
        return await Task.Run(() => ReadPixels(hwnd, rect));
    }

    static Sample ReadPixels(nint hwnd, Windows.Foundation.Rect region)
    {
        if (GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != Environment.ProcessId || !GetClientRect(hwnd, out var rect))
            throw new Exception("Window unavailable");
        int w = rect.Right, h = rect.Bottom;
        if (w < 100 || h < 100 || w * h > 30000000)
            throw new Exception("Unexpected capture bounds");
        var info = new Header { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        var dc = CreateCompatibleDC(0);
        if (dc == 0)
            throw new Exception("Capture DC unavailable");
        nint bitmap = 0, old = 0;
        try
        {
            bitmap = CreateDIBSection(dc, ref info, 0, out var ptr, 0, 0);
            if (bitmap == 0 || ptr == 0)
                throw new Exception("Capture allocation failed");
            old = SelectObject(dc, bitmap);
            // PW_CLIENTONLY | PW_RENDERFULLCONTENT, covering the XAML compositor.
            if (!PrintWindow(hwnd, dc, 3))
                throw new Exception("Test window could not be sampled");
            int white = 0, black = 0, transitions = 0, n = 0, low = 255, high = 0;
            int left = (int)Math.Round(region.X), top = (int)Math.Round(region.Y);
            int endX = (int)Math.Round(region.Right), endY = (int)Math.Round(region.Bottom);
            if (left < 0 || top < 0 || endX > w || endY > h || endX <= left || endY <= top)
                throw new Exception($"Test area outside the window {w}x{h}, [{left},{top},{endX},{endY}]");
            int lightLeft = endX, lightRight = -1;
            var row = new int[endX - left];
            for (int y = top; y < endY; y++)
            {
                Marshal.Copy(ptr + 4 * (w * y + left), row, 0, row.Length);
                int prior = -1;
                for (int x = 0; x < row.Length; x++)
                {
                    int pixel = row[x];
                    int value = ((pixel & 255) * 29 + ((pixel >> 8) & 255) * 150 + ((pixel >> 16) & 255) * 77) / 256;
                    low = Math.Min(low, value);
                    high = Math.Max(high, value);
                    n++;
                    if (value > 180)
                    {
                        white++;
                        lightLeft = Math.Min(lightLeft, left + x);
                        lightRight = Math.Max(lightRight, left + x);
                    }
                    if (value < 75)
                        black++;
                    if (prior >= 0 && Math.Abs(value - prior) > 90)
                        transitions++;
                    prior = value;
                }
            }
            Array.Clear(row);
            return new(endX - left, endY - top, 100 * white / n, 100 * black / n, transitions, high - low, lightLeft, lightRight);
        }
        finally
        {
            if (old != 0)
                SelectObject(dc, old);
            if (bitmap != 0)
                DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }
}
#endif
