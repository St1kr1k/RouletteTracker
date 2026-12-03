using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using RouletteTracker.Core;

namespace RouletteTracker.App;

/// <summary>Окошко поверх игры (игра — в режиме «Оконный без рамки» / «В окне»). Клики проходят сквозь него.</summary>
public sealed class OverlayWindow : Window
{
    private readonly Border _dot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _counter = Visuals.Label("", 11, Visuals.Muted);
    private readonly StackPanel _lastRow = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _strength = Visuals.Label("", 11, Visuals.Muted);
    private readonly ContentControl _meter = new() { Margin = new Thickness(8, 0, 8, 0) };
    private readonly StackPanel _bets = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _reasons = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _footer = Visuals.Label("", 10.5, Visuals.Dim);
    private readonly StackPanel _missing = new() { Margin = new Thickness(0, 10, 0, 0) };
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
        Width = 316;

        // Шапка: ● РУЛЕТКА ............ сессия 12 · всего 340
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(_dot);
        title.Children.Add(Visuals.Label("РУЛЕТКА", 11, Visuals.Gold, FontWeights.Bold));
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(_counter, Dock.Right);
        _counter.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_counter);
        header.Children.Add(title);

        // СТАВЬ ▮▮▯ заметный намёк
        var betHeader = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        var betTitle = Visuals.Label("СТАВЬ", 11, Visuals.Gold, FontWeights.Bold);
        betTitle.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(betTitle, Dock.Left);
        DockPanel.SetDock(_meter, Dock.Left);
        betHeader.Children.Add(betTitle);
        betHeader.Children.Add(_meter);
        _strength.VerticalAlignment = VerticalAlignment.Center;
        betHeader.Children.Add(_strength);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_lastRow);
        stack.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 12, 0, 0), Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });
        stack.Children.Add(betHeader);
        stack.Children.Add(_bets);
        stack.Children.Add(_reasons);
        stack.Children.Add(_missing);
        _footer.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_footer);

        var gold = Visuals.GoldColor;
        Content = new Border
        {
            Margin = new Thickness(10), // место под тень
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, gold.R, gold.G, gold.B)),
            Background = new LinearGradientBrush(Color.FromArgb(235, 26, 29, 37), Color.FromArgb(235, 13, 15, 19), 90),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 0, Opacity = 0.6 },
            Child = stack,
        };

        SourceInitialized += (_, _) => Native.SetOverlayStyle(this, clickThrough: true);
        MouseLeftButtonDown += (_, e) => { if (_movable && e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Update(null, [], false, [], [], "");
    }

    public void SetMovable(bool movable)
    {
        _movable = movable;
        Native.SetOverlayStyle(this, clickThrough: !movable);
        Cursor = movable ? Cursors.SizeAll : null;
    }

    /// <param name="session">Прокруты текущей сессии (пусто, если сессия ещё не началась).</param>
    /// <param name="missing">Числа, которые ещё не выпадали за выбранный период стола.</param>
    public void Update(AnalysisReport? report, IReadOnlyList<Spin> session, bool tracking, IReadOnlyList<Prediction> top,
        IReadOnlyList<int> missing, string missingScope)
    {
        // Ещё не выпали (показываем, когда осталось немного — иначе это просто полстола)
        _missing.Children.Clear();
        if (missing.Count is > 0 and <= 12)
        {
            _missing.Children.Add(Visuals.Label($"ЕЩЁ НЕ ВЫПАЛИ {missingScope.ToUpperInvariant()} ({missing.Count})", 11, Visuals.Gold, FontWeights.Bold));
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var n in missing)
            {
                var chip = Visuals.Chip(n, 26);
                chip.Margin = new Thickness(0, 0, 4, 4);
                wrap.Children.Add(chip);
            }
            _missing.Children.Add(wrap);
        }

        int pockets = report?.Pockets ?? 37;
        _dot.Background = tracking ? Visuals.Live : Visuals.Dim;
        _counter.Text = $"сессия {session.Count} · всего {report?.TotalSpins ?? 0}";

        // Последнее число крупно + лента предыдущих, тускнеющая к старым
        _lastRow.Children.Clear();
        if (session.Count == 0)
        {
            var wait = Visuals.Label(tracking ? "Ждём первый прокрут…" : "Нажмите «Старт» в программе", 12, Visuals.Muted);
            wait.Height = 46;
            wait.Padding = new Thickness(0, 14, 0, 0);
            _lastRow.Children.Add(wait);
        }
        else
        {
            _lastRow.Children.Add(Visuals.Chip(session[^1].Number, 46));
            var history = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            for (int i = session.Count - 2, shown = 0; i >= 0 && shown < 8; i--, shown++)
            {
                var chip = Visuals.Chip(session[i].Number, 24, opacity: 1 - shown * 0.09);
                chip.Margin = new Thickness(0, 0, 3, 0);
                history.Children.Add(chip);
            }
            _lastRow.Children.Add(history);
        }

        // Прогноз: три фишки, лучшая — с золотым свечением
        _bets.Children.Clear();
        _reasons.Children.Clear();
        if (top.Count == 0)
        {
            _meter.Content = Visuals.Meter(0);
            _strength.Text = "";
            _strength.Foreground = Visuals.Muted;
            var msg = Visuals.Label(session.Count == 0
                    ? "Прогноз появится после первого числа сессии."
                    : $"После {Wheel.Label(session[^1].Number)} пар ещё не было — ждём.", 12, Visuals.Muted);
            _reasons.Children.Add(msg);
        }
        else
        {
            int level = Predictor.StrengthLevel(top[0], pockets);
            _meter.Content = Visuals.Meter(level);
            _strength.Text = Predictor.Strength(top[0], pockets);
            _strength.Foreground = level >= 2 ? Visuals.Gold : Visuals.Muted;

            for (int i = 0; i < top.Count; i++)
            {
                var p = top[i];
                var col = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 22, 0, 0, 0) };
                col.Children.Add(Visuals.Chip(p.Number, 54, highlight: i == 0));
                var pct = Visuals.Label($"{p.Probability * 100:0.0}%", 13, i == 0 ? Visuals.Gold : Visuals.Text, FontWeights.SemiBold);
                pct.HorizontalAlignment = HorizontalAlignment.Center;
                pct.Margin = new Thickness(0, 5, 0, 0);
                col.Children.Add(pct);
                _bets.Children.Add(col);

                var numberBrush = Wheel.ColorOf(p.Number) switch
                {
                    PocketColor.Red => Visuals.Solid(Color.FromRgb(0xF0, 0x55, 0x5F)),
                    PocketColor.Green => Visuals.Solid(Color.FromRgb(0x3C, 0xC8, 0x7A)),
                    _ => Visuals.Text,
                };
                var line = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
                line.Inlines.Add(new Run(Wheel.Label(p.Number) + "  ") { Foreground = numberBrush, FontWeight = FontWeights.Bold });
                line.Inlines.Add(new Run(p.Reason) { Foreground = Visuals.Muted });
                _reasons.Children.Add(line);
            }
        }

        if (report is null) { _footer.Text = ""; return; }
        string accuracy = "Точность раньше: " + ReportText.PredictorCheck(report.PredictorCheck);
        string data = report.EnoughData ? "" : $"\nПар собрано: {report.ValidTransitions}. Чем больше, тем точнее (после ~300 уже увереннее).";
        string signal = report.EnoughData && report.AnySignal ? "\nЕсть сигнал — см. «Статистика»." : "";
        _footer.Text = accuracy + data + signal;
        _footer.Foreground = signal.Length > 0 ? Visuals.Gold : Visuals.Dim;
    }
}
