using Microsoft.UI.Xaml.Markup;

using Microsoft.UI.Text;
using Windows.UI.ViewManagement;
using Windows.Foundation;

namespace Bili.Desktop;

public record Palette(string Id, string Name, string Light, string Night, string SideLight, string SideNight, string MarkLight, string MarkNight);
public static class Ink
{
    public static readonly Palette[] Choices = [
        new("mint","薄荷青","007563","65E2C2","F1F8F5","1B2522","D9F3E9","153C32"),
        new("sky","天空蓝","175FBC","88C7FF","F1F6FF","162337","DBEBFF","16355B"),
        new("sakura","樱花粉","B12661","FF9EC2","FFF3F7","301E2A","FFE0ED","52243C"),
        new("iris","藤萝紫","6740BD","C3ACFF","F6F3FF","231E34","EAE3FF","3E2D61"),
        new("amber","琥珀橙","A1420B","FFB178","FFF5EC","30251C","FFE7D0","4B2F1B"),
        new("pine","松林绿","376826","A6DA8B","F2F8EE","202C1A","E1F2D4","2B411F"),
        new("mocha","奶咖棕","805233","E5BC95","F9F5EF","2A231E","F2E4D6","47362A"),
        new("graphite","石墨灰","3E495A","C4D2E7","F3F5F7","1F2229","E1E6EE","323B47")
    ];
    public static WinColor Rgb(string s, byte opacity = 255)
    {
        var c = Convert.ToUInt32(s, 16);
        return WinColor.FromArgb(opacity, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }
    public static SolidColorBrush Paint(string s, byte opacity = 255) => new(Rgb(s, opacity));
    public static bool Dark
    {
        get; private set;
    }
    public static readonly SolidColorBrush Paper = new(), Side = new(), Mark = new(), Accent = new(), OnAccent = new(), Body = new(), Subtle = new(), Line = new(), Soft = new(), Quiet = new(), Tab = new(), OnTab = new(), Danger = new(), White = Paint("FFFFFF"), Black = Paint("090C0F"), Clear = Paint("000000", 0);
    public static readonly SolidColorBrush VideoAccent = new();
    public static ElementTheme Mode => Dark ? ElementTheme.Dark : ElementTheme.Light;
    public static void Use(Preferences p, UISettings system)
    {
        bool contrast = new AccessibilitySettings().HighContrast;
        var bg = system.GetColorValue(UIColorType.Background);
        Dark = contrast || p.Brightness == Brightness.Auto ? bg.R + bg.B + bg.G < 384 : p.Brightness == Brightness.Dark;
        var c = Choices.FirstOrDefault(x => x.Id == p.Palette) ?? Choices[0];
        Accent.Color = Rgb(Dark ? c.Night : c.Light);
        VideoAccent.Color = Rgb(c.Night);
        OnAccent.Color = Rgb(Dark ? "101B1B" : "FFFFFF");
        Paper.Color = Rgb(Dark ? "121619" : "FFFFFF");
        Side.Color = Rgb(Dark ? c.SideNight : c.SideLight);
        Mark.Color = Rgb(Dark ? c.MarkNight : c.MarkLight);
        Body.Color = Rgb(Dark ? "F2F6F5" : "112B28");
        Subtle.Color = Rgb(Dark ? "AFBDBF" : "506568");
        Quiet.Color = Rgb(Dark ? "9AADB1" : "667779");
        Line.Color = Rgb(Dark ? "30393C" : "E3EBE9");
        Soft.Color = Rgb(Dark ? "222A2E" : "F2F6F5");
        if (Dark && p.BlackPaper)
        {
            Paper.Color = Rgb("000000");
            Side.Color = Rgb("080808");
        }
        if (p.AccentHex is { Length: 6 } hex && hex.All(char.IsAsciiHexDigit))
        {
            var color = Rgb(hex);
            double light = .299 * color.R + .587 * color.G + .114 * color.B;
            double blend = Dark ? Math.Clamp((155 - light) / (255 - light + .001), 0, 1) : Math.Clamp((light - 98) / (light + .001), 0, 1);
            byte Adapt(byte channel) => (byte)Math.Round((1 - blend) * channel + blend * (Dark ? 255 : 0));
            Accent.Color = WinColor.FromArgb(255, Adapt(color.R), Adapt(color.G), Adapt(color.B));
            byte MarkChannel(byte channel) => (byte)Math.Round((Dark ? 10 : 212) + channel * .17);
            Mark.Color = WinColor.FromArgb(255, MarkChannel(Accent.Color.R), MarkChannel(Accent.Color.G), MarkChannel(Accent.Color.B));
            VideoAccent.Color = Dark ? Accent.Color : WinColor.FromArgb(255, (byte)(127 + color.R/2), (byte)(127 + color.G/2), (byte)(127 + color.B/2));
        }
        var basis = Accent.Color;
        Tab.Color = Dark ? basis : c.Id == "mint" && p.AccentHex == "" ? Rgb("17332F") : WinColor.FromArgb(255, (byte)(basis.R * .57), (byte)(basis.G * .57), (byte)(basis.B * .57));
        OnTab.Color = Rgb(Dark ? "0C1817" : "FFFFFF");
        Danger.Color = Rgb(Dark ? "FFAA98" : "AE3A29");
        if (contrast)
        {
            Body.Color = Quiet.Color = Subtle.Color = Line.Color = Accent.Color = Danger.Color = system.GetColorValue(UIColorType.Foreground);
            Paper.Color = Side.Color = Mark.Color = Soft.Color = OnAccent.Color = OnTab.Color = bg;
            Tab.Color = Body.Color;
            VideoAccent.Color = White.Color;
        }
    }
}

internal static partial class UI
{

    public static GridLength Star() => new(1, GridUnitType.Star);
    public static Grid Matrix(string cols = "*", string rows = "*")
    {
        static GridLength Parse(string token) => token switch
        {
            "*" => Star(),
            "a" => GridLength.Auto,
            _ => new GridLength(double.Parse(token, System.Globalization.CultureInfo.InvariantCulture))
        };
        var grid = new Grid();
        if (cols != "*")
            foreach (string s in cols.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Parse(s) });
        if (rows != "*")
            foreach (string s in rows.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                grid.RowDefinitions.Add(new RowDefinition { Height = Parse(s) });
        return grid;
    }
    public static T Add<T>(this Grid grid, T child, int x = 0, int y = 0, int width = 1, int height = 1) where T : FrameworkElement
    {
        Grid.SetColumn(child, x);
        Grid.SetRow(child, y);
        Grid.SetColumnSpan(child, width);
        Grid.SetRowSpan(child, height);
        grid.Children.Add(child);
        return child;
    }
    public static StackPanel Stack(double gap = 8, bool row = false, params UIElement[] children)
    {
        var p = new StackPanel { Spacing = gap, Orientation = row ? Orientation.Horizontal : Orientation.Vertical };
        foreach (var item in children)
            p.Children.Add(item);
        return p;
    }
    public static TextBlock Text(string? str, double size = 14, Brush? color = null, bool strong = false, int lines = 1)
    {
        var t = new TextBlock
        {
            Text = str ?? "",
            FontSize = size,
            Foreground = color ?? Body,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap,
            VerticalAlignment = Vertical.Center,
            MaxLines = lines
        };
        return t;
    }
    public static Border PanelOf(UIElement child, Brush? bg = null, int radius = 10, Thickness? padding = null) =>
        new()
        {
            Child = child,
            Background = bg ?? Clear,
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness()
        };
    public static FrameworkElement Icon(string name, Brush? color = null, double size = 18, bool filled = false)
    {
        string glyph = name switch
        {
            "Theater" => "M4 5H20Q22 5 22 7V17Q22 19 20 19H4Q2 19 2 17V7Q2 5 4 5Z",
            "ExitTheater" => "M2 5H22 M2 19H22 M6 9H18V15H6Z",
            "RestorePicture" => "M21 10V5H3V19H9 M12 13H22V21H12Z M10 12L6 8 M6 12V8H10",
            "Discussion" => "M5 4H19Q22 4 22 7V15Q22 18 19 18H10L5 22V18Q2 18 2 15V7Q2 4 5 4Z M7 9H17 M7 13H13",
            "Like" => "M3 10H7V21H3Q2 21 2 20V11Q2 10 3 10Z M7 11L11 5L11.7 2Q15 2 15 5L14 9H20Q22.5 9 22 11.6L20 19Q19.5 21 17.5 21H10L7 20",
            "Coin" => "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2Z M7.5 7.5L16.5 6.5 M12 7V18 M8 15.5V10.8H16V15.5",
            "Favorite" => "M12 2L15.1 8.45L22.3 9.45L17.1 14.5L18.4 21.6L12 18.2L5.6 21.6L6.9 14.5L1.7 9.45L8.9 8.45Z",
            _ => Glyphs.Data.GetValueOrDefault(name, Glyphs.Data["Info"])
        };
        // WinUI paths own their geometry. Reuse the glyph strings only.
        var data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), glyph);
        var canvas = new Canvas { Width = size, Height = size, VerticalAlignment = Vertical.Center, IsHitTestVisible = false };
        var path = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = data,
            RenderTransform = new ScaleTransform { ScaleX = size / 24, ScaleY = size / 24 },
            StrokeThickness = 1.85,
            Stroke = color ?? Subtle,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = filled ? color ?? Accent : null
        };
        canvas.Children.Add(path);
        return canvas;
    }
    public static FrameworkElement Label(string? glyph, string? text, Brush color, double size = 14, bool strong = false, double iconSize = 18, bool fill = false)
    {
        if (string.IsNullOrEmpty(text))
            return Icon(glyph ?? "Info", color, iconSize, fill);
        if (string.IsNullOrEmpty(glyph))
            return Text(text, size, color, strong);
        return Stack(8, true, Icon(glyph, color, iconSize, fill), Text(text, size, color, strong));
    }
    public static void Help(FrameworkElement element, string hint)
    {
        AutomationProperties.SetName(element, hint);
        ToolTipService.SetToolTip(element, hint);
    }
    public static Button Btn(string? glyph, string? text, Action? onClick = null, Brush? fg = null, Brush? bg = null, string? tip = null, double size = 14, double icon = 18, bool strong = true)
    {
        var b = new Button
        {
            Background = bg ?? Clear,
            Foreground = fg ?? Body,
            BorderBrush = Clear,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(string.IsNullOrEmpty(text) ? 8 : 13, 0, string.IsNullOrEmpty(text) ? 8 : 13, 0),
            MinWidth = 34,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = Vertical.Center,
            Content = Label(glyph, text, fg ?? Body, size, strong, icon)
        };
        if (!string.IsNullOrWhiteSpace(tip))
            Help(b, tip);
        else if (!string.IsNullOrWhiteSpace(text))
            AutomationProperties.SetName(b, text);
        if (onClick != null)
            b.Click += (_, _) => onClick();
        return b;
    }
    public static Button Primary(string? glyph, string text, Action onClick) => Btn(glyph, text, onClick, OnAccent, Accent);
    public static Button Plain(string? glyph, string text, Action onClick) => Btn(glyph, text, onClick, Body, Soft);
    public static void Visible(this UIElement el, bool visible) => el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility ShowIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static ScrollViewer Scroll(UIElement content) =>
        new()
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            IsTabStop = false
        };
    public static Grid Split(FrameworkElement main, FrameworkElement right, double gap = 10)
    {
        var g = Matrix("* a", "a");
        g.ColumnSpacing = gap;
        g.Add(main);
        g.Add(right, 1);
        return g;
    }
    public static FrameworkElement MarkLogo(double size = 34)
    {
        var g = Matrix();
        g.Width = size;
        g.Height = size;
        var box = PanelOf(new Grid(), Accent, (int)(size * .31));
        box.RenderTransformOrigin = new Point(.5, .5);
        box.RenderTransform = new RotateTransform { Angle = -6 };
        g.Add(box);
        var play = Icon("Play", OnAccent, size * .59, true);
        play.Margin = new Thickness(2, 0, 0, 0);
        play.HorizontalAlignment = Horizontal.Center;
        g.Add(play);
        return g;
    }
    public static TextBlock TitleText(string name)
    {
        var t = Text(name, 26, Body, true);
        t.FontWeight = FontWeights.Bold;
        return t;
    }
    public static Border Rule() => new() { Height = 1, Background = Line, VerticalAlignment = Vertical.Center };
    public static Thickness Inset(double x, double y) => new(x, y, x, y);
    public static void ToClipboard(string s)
    {
        var p = new Windows.ApplicationModel.DataTransfer.DataPackage();
        p.SetText(s);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(p);
    }
    public static string Reason(Exception ex) => ex switch
    {
        CatalogError or InvalidDataException or InvalidOperationException or ArgumentException => ex.Message,
        FileNotFoundException => "找不到本机文件，请确认原文件仍在。",
        UnauthorizedAccessException => "没有读写此位置的权限，请换个目录。",
        OperationCanceledException => "已取消操作。",
        HttpRequestException => "无法连接服务，请检查网络。",
        IOException => "文件无法读写，请检查同名文件、磁盘容量与权限。",
        _ => "暂时无法完成，可稍后再试。"
    };
}
