using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RouletteTracker.Core;

namespace RouletteTracker.App;

/// <summary>Маленькое окошко поверх игры (игра должна быть в режиме «Окно без рамки» / «В окне»).</summary>
public sealed class OverlayWindow : Window
{
    private readonly TextBlock _last = new() { FontSize = 22, FontWeight = FontWeights.Bold };
    private readonly TextBlock _session = new() { FontSize = 12, Foreground = Brushes.Gainsboro };
    private readonly TextBlock _bet = new() { FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.Gold, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _betInfo = new() { FontSize = 12, Foreground = Brushes.Gainsboro, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _followers = new() { FontSize = 13, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _verdict = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hyp = new() { FontSize = 12, Foreground = Brushes.LightSkyBlue, TextWrapping = TextWrapping.Wrap };
    private bool _movable;

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 330;

        var stack = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(_last);
        _session.Margin = new Thickness(10, 8, 0, 0);
        head.Children.Add(_session);
        stack.Children.Add(head);
        stack.Children.Add(_bet);
        stack.Children.Add(_betInfo);
        _followers.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(_followers);
        _verdict.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(_verdict);
        stack.Children.Add(_hyp);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(200, 18, 18, 22)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 8),
            Child = stack,
        };

        SourceInitialized += (_, _) => Native.SetOverlayStyle(this, clickThrough: true);
        MouseLeftButtonDown += (_, e) => { if (_movable && e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Update(null, null, 0, false, []);
    }

    public void SetMovable(bool movable)
    {
        _movable = movable;
        Native.SetOverlayStyle(this, clickThrough: !movable);
        Cursor = movable ? Cursors.SizeAll : null;
    }

    public void Update(AnalysisReport? report, Spin? last, int sessionSpins, bool tracking, IReadOnlyList<Prediction> top)
    {
        if (top.Count > 0)
        {
            _bet.Text = "Ставь: " + string.Join(" · ", top.Select(p => Wheel.Label(p.Number)));
            _betInfo.Text = string.Join("\n", top.Select(p => $"{Wheel.Label(p.Number)} — {p.Probability * 100:0.0}%: {p.Reason}"))
                            + $"\n{Predictor.Strength(top[0], report?.Pockets ?? 37)} · точность раньше: "
                            + (report is null ? "—" : ReportText.PredictorCheck(report.PredictorCheck));
        }
        else
        {
            _bet.Text = "";
            _betInfo.Text = "";
        }

        if (last is null)
        {
            _last.Text = "—";
            _last.Foreground = Brushes.Gray;
        }
        else
        {
            var c = Wheel.ColorOf(last.Number);
            _last.Text = Wheel.Label(last.Number);
            _last.Foreground = c switch
            {
                PocketColor.Red => new SolidColorBrush(Color.FromRgb(240, 70, 70)),
                PocketColor.Green => new SolidColorBrush(Color.FromRgb(60, 200, 90)),
                _ => Brushes.White,
            };
        }
        _session.Text = (tracking ? "● " : "○ ") + $"сессия: {sessionSpins} · всего: {report?.TotalSpins ?? 0}";
        _session.Foreground = tracking ? Brushes.LightGreen : Brushes.Gray;

        if (report is null || last is null)
        {
            _followers.Text = "";
            _verdict.Text = last is null ? "Новая сессия — прогноз по общей частоте." : "";
            _verdict.Foreground = Brushes.Gray;
            _hyp.Text = "";
            return;
        }

        _followers.Text = ReportText.Followers(report, last.Number);
        _verdict.Text = !report.EnoughData
            ? $"Данных: {report.ValidTransitions}/300 переходов — прогноз по первым намёкам."
            : report.AnySignal ? "Есть сигнал — подробности во вкладке «Статистика»." : "";
        _verdict.Foreground = report.AnySignal && report.EnoughData ? Brushes.Gold : Brushes.Silver;

        var hyps = report.Hypotheses.Where(h => h.Hypothesis.From == last.Number).ToList();
        _hyp.Text = string.Join("\n", hyps.Select(h => "Гипотеза " + ReportText.Hypothesis(h)));
    }
}
