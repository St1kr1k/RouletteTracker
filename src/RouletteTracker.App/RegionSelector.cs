using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RouletteTracker.App;

/// <summary>Полупрозрачный слой на весь экран: тянем мышью рамку вокруг числа (или полоски истории).</summary>
public sealed class RegionSelector : Window
{
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)) };
    private readonly Rectangle _rect = new()
    {
        Stroke = Brushes.Lime, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(40, 0, 255, 0)),
        Visibility = Visibility.Collapsed,
    };
    private Point _start;
    private bool _dragging;

    public ScreenRegion? Result { get; private set; }

    public RegionSelector()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Cursor = Cursors.Cross;

        var hint = new TextBlock
        {
            Text = "Обведите рамкой выпавшее число (или полоску последних чисел). Esc — отмена.",
            Foreground = Brushes.White, FontSize = 22, Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
            Padding = new Thickness(12, 6, 12, 6),
        };
        Canvas.SetLeft(hint, 40);
        Canvas.SetTop(hint, 40);
        _canvas.Children.Add(hint);
        _canvas.Children.Add(_rect);
        Content = _canvas;

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        MouseLeftButtonDown += (_, e) =>
        {
            _start = e.GetPosition(_canvas);
            _dragging = true;
            _rect.Visibility = Visibility.Visible;
            Update(_start);
            CaptureMouse();
        };
        MouseMove += (_, e) => { if (_dragging) Update(e.GetPosition(_canvas)); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            var end = e.GetPosition(_canvas);
            // PointToScreen даёт настоящие пиксели экрана — их и снимаем.
            var a = PointToScreen(_start);
            var b = PointToScreen(end);
            int x = (int)Math.Round(Math.Min(a.X, b.X)), y = (int)Math.Round(Math.Min(a.Y, b.Y));
            int w = (int)Math.Round(Math.Abs(a.X - b.X)), h = (int)Math.Round(Math.Abs(a.Y - b.Y));
            if (w >= 8 && h >= 8) Result = new ScreenRegion { X = x, Y = y, Width = w, Height = h };
            Close();
        };
    }

    private void Update(Point p)
    {
        Canvas.SetLeft(_rect, Math.Min(p.X, _start.X));
        Canvas.SetTop(_rect, Math.Min(p.Y, _start.Y));
        _rect.Width = Math.Abs(p.X - _start.X);
        _rect.Height = Math.Abs(p.Y - _start.Y);
    }
}
