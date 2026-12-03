using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RouletteTracker.Core;

namespace RouletteTracker.App;

public sealed record Chip(string Label, Brush Brush, double Opacity, string Tip);

public partial class MainWindow : Window
{
    private static readonly Brush Red = Frozen(Color.FromRgb(200, 40, 40));
    private static readonly Brush Black = Frozen(Color.FromRgb(30, 30, 30));
    private static readonly Brush Green = Frozen(Color.FromRgb(30, 140, 60));

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Tracker _tracker;
    private readonly OverlayWindow _overlay = new();
    private readonly ObservableCollection<Chip> _chips = [];
    private List<Hypothesis> _hypotheses = JsonFile.LoadOrDefault<List<Hypothesis>>(AppSettings.HypothesesPath);
    private AnalysisReport? _report;
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();
        _tracker = new Tracker(_settings);
        _tracker.SpinsChanged += _ => Recompute();
        _tracker.Status += s => StatusText.Text = s;
        _tracker.Read += r =>
        {
            PreviewImage.Source = r.Preview;
            OcrText.Text = "OCR: " + (string.IsNullOrWhiteSpace(r.RawText) ? "(пусто)" : r.RawText.Replace('\n', ' '));
        };
        SessionChips.ItemsSource = _chips;

        ModeBox.SelectedIndex = (int)_settings.Mode;
        WheelBox.SelectedIndex = (int)_settings.Wheel;
        PreprocessBox.SelectedIndex = (int)_settings.Preprocess;
        HistoryDirBox.SelectedIndex = _settings.HistoryVertical ? 1 : 0;
        NewestFirstBox.IsChecked = _settings.HistoryNewestFirst;
        GapBox.Text = _settings.MaxGapMinutes.ToString(CultureInfo.CurrentCulture);
        IntervalBox.Text = _settings.IntervalMs.ToString(CultureInfo.CurrentCulture);
        OverlayBox.IsChecked = _settings.OverlayEnabled;
        RegionText.Text = _settings.Region is null ? "Область не выбрана" : "Область: " + _settings.Region;
        HistoryPanel.Visibility = _settings.Mode == DetectMode.History ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;

        Loaded += (_, _) =>
        {
            PlaceOverlay();
            if (_settings.OverlayEnabled) _overlay.Show();
            Recompute();
        };
        Closing += (_, _) =>
        {
            SaveOverlayPosition();
            _settings.Save();
            _overlay.Close();
        };
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // ---------- отслеживание ----------

    private void SelectRegion_Click(object sender, RoutedEventArgs e)
    {
        bool overlayVisible = _overlay.IsVisible;
        _overlay.Hide();
        WindowState = WindowState.Minimized;
        var sel = new RegionSelector();
        sel.ShowDialog();
        WindowState = WindowState.Normal;
        if (overlayVisible) _overlay.Show();
        if (sel.Result is null) return;

        _settings.Region = sel.Result;
        _settings.Save();
        RegionText.Text = "Область: " + sel.Result;
        _tracker.ApplySettings();
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        _tracker.Start();
        UpdateButtons();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _tracker.Stop();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        StartButton.IsEnabled = !_tracker.Running;
        StopButton.IsEnabled = _tracker.Running;
        Recompute();
    }

    private void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Mode = (DetectMode)Math.Max(0, ModeBox.SelectedIndex);
        _settings.Wheel = (WheelType)Math.Max(0, WheelBox.SelectedIndex);
        _settings.Preprocess = (Preprocess)Math.Max(0, PreprocessBox.SelectedIndex);
        _settings.HistoryVertical = HistoryDirBox.SelectedIndex == 1;
        _settings.HistoryNewestFirst = NewestFirstBox.IsChecked == true;
        HistoryPanel.Visibility = _settings.Mode == DetectMode.History ? Visibility.Visible : Visibility.Collapsed;
        _settings.Save();
        _tracker.ApplySettings();
        Recompute();
    }

    private bool TryManual(out int n)
    {
        if (Wheel.TryParse(ManualBox.Text, _settings.Wheel, out n)) return true;
        StatusText.Text = "Введите число 0–36" + (_settings.Wheel == WheelType.American ? " или 00." : ".");
        return false;
    }

    private void AddManual_Click(object sender, RoutedEventArgs e)
    {
        if (!TryManual(out var n)) return;
        _tracker.AddManual(n);
        ManualBox.Clear();
        ManualBox.Focus();
    }

    private void ManualBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddManual_Click(sender, e);
    }

    private void FixLast_Click(object sender, RoutedEventArgs e)
    {
        if (!TryManual(out var n)) return;
        _tracker.FixLast(n);
        ManualBox.Clear();
    }

    private void RemoveLast_Click(object sender, RoutedEventArgs e) => _tracker.RemoveLast();

    private void NewSession_Click(object sender, RoutedEventArgs e)
    {
        _tracker.NewSession();
        Recompute();
    }

    // ---------- статистика ----------

    private void Recompute()
    {
        _report = Analyzer.Analyze(_tracker.Spins, _settings.Wheel, _hypotheses);
        ReportBox.Text = ReportText.Full(_report);
        HypList.ItemsSource = _report.Hypotheses.Select(ReportText.Hypothesis).ToList();

        var last = _tracker.Spins.LastOrDefault();
        var session = last is null ? [] : _tracker.Spins.Where(s => s.Session == last.Session).ToList();
        bool sessionOpen = _tracker.SessionOpen && last is not null;

        _chips.Clear();
        foreach (var s in session.TakeLast(60))
        {
            var brush = Wheel.ColorOf(s.Number) switch
            {
                PocketColor.Red => Red,
                PocketColor.Green => Green,
                _ => Black,
            };
            _chips.Add(new Chip(Wheel.Label(s.Number), brush, s.Linked ? 1 : 0.45,
                $"{s.Time:HH:mm:ss} · {s.Source}" + (s.Linked ? "" : " · не связан с предыдущим")));
        }
        SessionHeader.Text = sessionOpen
            ? $"Текущая сессия №{last!.Session}: {session.Count} прокрутов (последние 60)"
            : last is null ? "Прокрутов пока нет" : $"Последняя сессия №{last.Session}: {session.Count} прокрутов. Новый прокрут начнёт новую сессию.";

        // Прогноз: два последних числа текущей сессии (если цепочка без пропусков).
        int? prev = sessionOpen ? last!.Number : null;
        int? prev2 = sessionOpen && last!.Linked && session.Count >= 2 ? session[^2].Number : null;
        var top = Predictor.Build(_tracker.Spins, _settings.Wheel).Predict(prev2, prev);
        PredictionText.Text = ReportText.Predictions(top, _report.Pockets) +
                              "\nТочность на прошлых прокрутах: " + ReportText.PredictorCheck(_report.PredictorCheck);

        _overlay.Update(_report, sessionOpen ? last : null, sessionOpen ? session.Count : 0, _tracker.Running, top);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Recompute();

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { FileName = "roulette-spins.csv", Filter = "CSV|*.csv" };
        if (dlg.ShowDialog(this) == true) SpinStore.ExportCsv(_tracker.Spins, dlg.FileName);
    }

    // ---------- гипотезы ----------

    private void AddHypothesis_Click(object sender, RoutedEventArgs e)
    {
        if (!Wheel.TryParse(HypFrom.Text, _settings.Wheel, out var a) || !Wheel.TryParse(HypTo.Text, _settings.Wheel, out var b))
        {
            MessageBox.Show(this, "Нужны два числа рулетки.", "Гипотеза");
            return;
        }
        _hypotheses.Add(new Hypothesis(a, b, DateTimeOffset.Now));
        JsonFile.Save(AppSettings.HypothesesPath, _hypotheses);
        HypFrom.Clear();
        HypTo.Clear();
        Recompute();
    }

    private void RemoveHypothesis_Click(object sender, RoutedEventArgs e)
    {
        int i = HypList.SelectedIndex;
        if (i < 0 || i >= _hypotheses.Count) return;
        _hypotheses.RemoveAt(i);
        JsonFile.Save(AppSettings.HypothesesPath, _hypotheses);
        Recompute();
    }

    // ---------- настройки ----------

    private void Numbers_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (double.TryParse(GapBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var gap) && gap >= 0.5 && gap <= 120)
            _settings.MaxGapMinutes = gap;
        if (int.TryParse(IntervalBox.Text, out var ms) && ms >= 150 && ms <= 3000)
            _settings.IntervalMs = ms;
        GapBox.Text = _settings.MaxGapMinutes.ToString(CultureInfo.CurrentCulture);
        IntervalBox.Text = _settings.IntervalMs.ToString(CultureInfo.CurrentCulture);
        _settings.Save();
        _tracker.ApplySettings();
    }

    private void Overlay_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.OverlayEnabled = OverlayBox.IsChecked == true;
        if (_settings.OverlayEnabled) _overlay.Show(); else _overlay.Hide();
        _settings.Save();
    }

    private void MoveOverlay_Changed(object sender, RoutedEventArgs e)
    {
        bool move = MoveOverlayBox.IsChecked == true;
        _overlay.SetMovable(move);
        if (!move)
        {
            SaveOverlayPosition();
            _settings.Save();
        }
    }

    private void PlaceOverlay()
    {
        if (double.IsNaN(_settings.OverlayLeft) || double.IsNaN(_settings.OverlayTop))
        {
            var area = SystemParameters.WorkArea;
            _overlay.Left = area.Right - _overlay.Width - 20;
            _overlay.Top = area.Top + 20;
        }
        else
        {
            _overlay.Left = _settings.OverlayLeft;
            _overlay.Top = _settings.OverlayTop;
        }
    }

    private void SaveOverlayPosition()
    {
        _settings.OverlayLeft = _overlay.Left;
        _settings.OverlayTop = _overlay.Top;
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.DataDir) { UseShellExecute = true });
    }
}
