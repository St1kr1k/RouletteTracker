using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using RouletteTracker.Core;

namespace RouletteTracker.App;

/// <summary>Общая палитра и «фишки» рулетки для окошка и главного окна.</summary>
public static class Visuals
{
    public static readonly Color RedColor = Color.FromRgb(0xC8, 0x1E, 0x2B);
    public static readonly Color BlackColor = Color.FromRgb(0x22, 0x23, 0x28);
    public static readonly Color GreenColor = Color.FromRgb(0x0E, 0x8A, 0x4A);
    public static readonly Color GoldColor = Color.FromRgb(0xD4, 0xAF, 0x37);

    public static readonly Brush Gold = Solid(GoldColor);
    public static readonly Brush Text = Solid(Color.FromRgb(0xE8, 0xE8, 0xEC));
    public static readonly Brush Muted = Solid(Color.FromRgb(0x98, 0x9E, 0xAA));
    public static readonly Brush Dim = Solid(Color.FromRgb(0x5A, 0x60, 0x6C));
    public static readonly Brush Live = Solid(Color.FromRgb(0x4C, 0xD9, 0x7B));

    public static Brush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Color ColorOf(int n) => Wheel.ColorOf(n) switch
    {
        PocketColor.Red => RedColor,
        PocketColor.Green => GreenColor,
        _ => BlackColor,
    };

    private static Color Lighten(Color c, double k) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * k), (byte)(c.G + (255 - c.G) * k), (byte)(c.B + (255 - c.B) * k));

    /// <summary>Объёмная заливка фишки: светлее в центре сверху.</summary>
    public static Brush ChipFill(int n)
    {
        var c = ColorOf(n);
        var b = new RadialGradientBrush(Lighten(c, 0.28), c)
        {
            GradientOrigin = new Point(0.4, 0.3),
            Center = new Point(0.45, 0.4),
            RadiusX = 0.7,
            RadiusY = 0.7,
        };
        b.Freeze();
        return b;
    }

    /// <summary>Фишка казино: цветной круг, пунктирное кольцо, число.</summary>
    public static FrameworkElement Chip(int n, double size, bool highlight = false, double opacity = 1)
    {
        var g = new Grid { Width = size, Height = size, Opacity = opacity };
        g.Children.Add(new Ellipse
        {
            Fill = ChipFill(n),
            Stroke = highlight ? Gold : new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)),
            StrokeThickness = highlight ? Math.Max(2, size * 0.05) : Math.Max(1, size * 0.03),
        });
        g.Children.Add(new Ellipse
        {
            Margin = new Thickness(size * 0.11),
            Stroke = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
            StrokeThickness = Math.Max(1, size * 0.045),
            StrokeDashArray = [1.6, 1.4],
        });
        g.Children.Add(new TextBlock
        {
            Text = Wheel.Label(n),
            Foreground = Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = size * 0.38,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (highlight)
            g.Effect = new DropShadowEffect { Color = GoldColor, BlurRadius = size * 0.35, ShadowDepth = 0, Opacity = 0.75 };
        return g;
    }

    /// <summary>Индикатор силы намёка: 3 сегмента.</summary>
    public static FrameworkElement Meter(int level, double width = 54)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 1; i <= 3; i++)
            p.Children.Add(new Border
            {
                Width = (width - 8) / 3,
                Height = 6,
                Margin = new Thickness(i == 1 ? 0 : 4, 0, 0, 0),
                CornerRadius = new CornerRadius(3),
                Background = i <= level ? Gold : Solid(Color.FromRgb(0x3A, 0x3F, 0x4A)),
            });
        return p;
    }

    public static TextBlock Label(string text, double size, Brush brush, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = brush,
        FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
    };
}
