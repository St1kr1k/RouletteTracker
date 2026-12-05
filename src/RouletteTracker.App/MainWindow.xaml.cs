using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RouletteTracker.Core;

namespace RouletteTracker.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Tracker _tracker;
    private readonly OverlayWindow _overlay = new();
    private List<Hypothesis> _hypotheses = JsonFile.LoadOrDefault<List<Hypothesis>>(AppSettings.HypothesesPath);
    private AnalysisReport? _report;
    private ScreenReading? _lastReading;
    private UpdateInfo? _update;
    private readonly System.Windows.Threading.DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(3) };
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();
        _tracker = new Tracker(_settings);
        _tracker.SpinsChanged += Recompute;
        _tracker.Status += s => StatusText.Text = s;
        _tracker.Read += r =>
        {
            _lastReading = r;
            PreviewImage.Source = r.Preview;
            OcrText.Text = string.IsNullOrWhiteSpace(r.RawText) ? "OCR: (пусто)" : r.RawText.Replace('\n', ' ');
        };
        SourceInitialized += (_, _) => Native.UseDarkTitleBar(this);

        LoadControls();
        _loading = false;
        LoadedTail();
    }

    private void LoadControls()
    {
        _loading = true;
        ModeBox.SelectedIndex = (int)_settings.Mode;
        WheelBox.SelectedIndex = (int)_settings.Wheel;
        PreprocessBox.SelectedIndex = (int)_settings.Preprocess;
        HistoryDirBox.SelectedIndex = _settings.HistoryVertical ? 1 : 0;
        ScopeBox.SelectedIndex = (int)_settings.TableScope;
        NewestFirstBox.IsChecked = _settings.HistoryNewestFirst;
        GapBox.Text = _settings.MaxGapMinutes.ToString(CultureInfo.CurrentCulture);
        IntervalBox.Text = _settings.IntervalMs.ToString(CultureInfo.CurrentCulture);
        OverlayBox.IsChecked = _settings.OverlayEnabled;
        RegionText.Text = _settings.Region is null ? "Область не выбрана" : "Область: " + _settings.Region;
        HistoryPanel.Visibility = _settings.Mode == DetectMode.History ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;
    }

    private void LoadedTail()
    {
        Loaded += (_, _) =>
        {
            Updater.CleanupOld();
            SubtitleText.Text = $"запись прокрутов и прогноз топ-3 · {Updater.CurrentLabel}";
            _updateTimer.Tick += async (_, _) => await CheckUpdateAsync();
            _updateTimer.Start();
            _ = CheckUpdateAsync();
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
        LiveDot.Background = _tracker.Running ? Visuals.Live : Visuals.Dim;
        LiveText.Text = _tracker.Running ? "идёт запись" : "остановлено";
        LiveText.Foreground = _tracker.Running ? Visuals.Live : Visuals.Muted;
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

    private void MergeSession_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Склеить текущую сессию с предыдущей?\n\nПоследнее число прошлой сессии и первое число этой станут парой. " +
                "Делайте так, только если вы не вставали из-за стола и между ними не было пропущенных прокрутов.",
                "Это та же сессия", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!_tracker.MergeWithPrevious()) StatusText.Text = "Склеивать не с чем: это первая сессия.";
    }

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

        var last = _tracker.LastOwn;
        var session = last is null ? [] : _tracker.Spins.Where(s => s.Session == last.Session).ToList();
        bool sessionOpen = _tracker.SessionOpen && last is not null;

        // Лента сессии
        SessionPanel.Children.Clear();
        foreach (var s in session.TakeLast(60))
        {
            var chip = Visuals.Chip(s.Number, 32, opacity: s.Linked ? 1 : 0.4);
            chip.Margin = new Thickness(0, 0, 5, 5);
            chip.ToolTip = $"{s.Time:HH:mm:ss} · {s.Source}" + (s.Linked ? "" : " · не связан с предыдущим");
            SessionPanel.Children.Add(chip);
        }
        SessionHeader.Text = sessionOpen
            ? $"СЕССИЯ №{last!.Session} · {session.Count} ПРОКРУТОВ"
            : last is null ? "ПРОКРУТОВ ПОКА НЕТ" : $"ПОСЛЕДНЯЯ СЕССИЯ №{last.Session} · {session.Count} · СЛЕДУЮЩИЙ ПРОКРУТ НАЧНЁТ НОВУЮ";

        // Прогноз: два последних числа текущей сессии (если цепочка без пропусков).
        int? prev = sessionOpen ? last!.Number : null;
        int? prev2 = sessionOpen && last!.Linked && session.Count >= 2 ? session[^2].Number : null;
        var top = Predictor.Build(_tracker.Spins, _settings.Wheel).Predict(prev2, prev);
        DrawPrediction(top);
        DrawStats(top);

        _overlay.Update(_report, sessionOpen ? session : [], _tracker.Running, top, MissingNumbers(),
            _settings.TableScope == TableScope.SinceMark ? "с обнуления" : "за сессию");
    }

    private void DrawPrediction(IReadOnlyList<Prediction> top)
    {
        PredictionPanel.Children.Clear();
        ReasonPanel.Children.Clear();
        if (_report is null) return;
        AccuracyText.Text = "Точность прогноза на прошлых прокрутах: " + ReportText.PredictorCheck(_report.PredictorCheck);
        if (top.Count == 0)
        {
            MeterHost.Content = Visuals.Meter(0, 72);
            StrengthText.Text = "";
            var last = _tracker.SessionOpen ? _tracker.LastOwn : null;
            ReasonPanel.Children.Add(Visuals.Label(last is null
                ? "Прогноз появится после первого числа сессии: показываются только пары «после X → Y»."
                : $"После {Wheel.Label(last.Number)} пар ещё не было — прогноз появится, когда наберутся данные.",
                13, Visuals.Muted));
            return;
        }

        int level = Predictor.StrengthLevel(top[0], _report.Pockets);
        MeterHost.Content = Visuals.Meter(level, 72);
        StrengthText.Text = Predictor.Strength(top[0], _report.Pockets);
        StrengthText.Foreground = level >= 2 ? Visuals.Gold : Visuals.Muted;

        for (int i = 0; i < top.Count; i++)
        {
            var p = top[i];
            var col = new StackPanel { Margin = new Thickness(0, 0, 28, 0) };
            col.Children.Add(Visuals.Chip(p.Number, 72, highlight: i == 0));
            var pct = Visuals.Label($"{p.Probability * 100:0.0}%", 16, i == 0 ? Visuals.Gold : Visuals.Text, FontWeights.SemiBold);
            pct.HorizontalAlignment = HorizontalAlignment.Center;
            pct.Margin = new Thickness(0, 6, 0, 0);
            col.Children.Add(pct);
            PredictionPanel.Children.Add(col);

            var line = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new System.Windows.Documents.Run(Wheel.Label(p.Number).PadLeft(2) + "   ")
                { FontWeight = FontWeights.Bold, Foreground = Visuals.Text, FontFamily = new FontFamily("Consolas") });
            line.Inlines.Add(new System.Windows.Documents.Run(p.Reason) { Foreground = Visuals.Muted });
            ReasonPanel.Children.Add(line);
        }
        AccuracyText.Text = "Точность прогноза на прошлых прокрутах: " + ReportText.PredictorCheck(_report.PredictorCheck);
    }

    private void DrawStats(IReadOnlyList<Prediction> top)
    {
        if (_report is null) return;
        var r = _report;
        VerdictText.Text = ReportText.Verdict(r);
        VerdictText.Foreground = r.EnoughData && r.AnySignal ? Visuals.Gold : Visuals.Text;

        KpiGrid.Children.Clear();
        AddKpi("ПРОКРУТОВ", r.TotalSpins.ToString());
        AddKpi("СЕССИЙ", r.Sessions.ToString());
        AddKpi("ПАР В СТАТИСТИКЕ", r.ValidTransitions.ToString());
        AddKpi("ТОЧНОСТЬ ТОП-3", r.PredictorCheck.Bets == 0 ? "—" : $"{r.PredictorCheck.HitRate * 100:0.0}%",
            $"наугад {r.PredictorCheck.ExpectedRate * 100:0.0}%");

        DrawTable(top);
    }

    /// <summary>Прокруты, которые учитывает стол при выбранном периоде.</summary>
    private List<Spin> TableSpins()
    {
        var all = _tracker.Spins.Where(x => Wheel.IsValid(x.Number, _settings.Wheel)).ToList();
        return _settings.TableScope switch
        {
            TableScope.Session when _tracker.LastOwn is { } last => all.Where(x => x.Session == last.Session).ToList(),
            TableScope.Session => [],
            TableScope.SinceMark when _settings.TableMark is { } mark =>
                all.Where(x => x.Time > mark && x.Source != SpinSource.Import).ToList(),
            _ => all,
        };
    }

    /// <summary>Числа, которые ещё не выпадали за выбранный период (для окошка).</summary>
    private List<int> MissingNumbers()
    {
        if (_settings.TableScope == TableScope.All) return [];
        var spins = TableSpins();
        if (spins.Count == 0) return [];
        var seen = spins.Select(x => x.Number).ToHashSet();
        return Wheel.Pockets(_settings.Wheel).Where(n => !seen.Contains(n)).ToList();
    }

    private void DrawTable(IReadOnlyList<Prediction> top)
    {
        var spins = TableSpins();
        int pockets = Wheel.PocketCount(_settings.Wheel);
        var counts = new int[pockets];
        foreach (var x in spins) counts[x.Number]++;
        bool period = _settings.TableScope != TableScope.All;
        var missing = Enumerable.Range(0, pockets).Where(n => counts[n] == 0).ToList();

        string scope = _settings.TableScope switch
        {
            TableScope.Session => "за эту сессию",
            TableScope.SinceMark => _settings.TableMark is { } m ? $"с обнуления ({m:dd.MM HH:mm})" : "с обнуления (ещё не обнулялся — всё время)",
            _ => "за всё время",
        };
        if (spins.Count == 0)
        {
            MissingText.Text = $"Прокрутов {scope} пока нет.";
            MissingText.Foreground = Visuals.Muted;
        }
        else if (period)
        {
            MissingText.Text = missing.Count == 0
                ? $"Прокрутов {scope}: {spins.Count}. Выпали все числа."
                : $"Прокрутов {scope}: {spins.Count}. Ещё не выпали ({missing.Count}): " +
                  string.Join(", ", missing.Select(Wheel.Label));
            MissingText.Foreground = missing.Count is > 0 and <= 8 ? Visuals.Gold : Visuals.Text;
        }
        else
        {
            MissingText.Text = $"Прокрутов {scope}: {spins.Count}.";
            MissingText.Foreground = Visuals.Text;
        }
        TableHint.Text = period
            ? "Яркие числа с золотой рамкой — ещё не выпадали; бледные — уже были (под числом — сколько раз). Свечение — числа прогноза. Общая статистика при обнулении не меняется."
            : "Под числом — сколько раз выпало. Золотая рамка — выпадает чаще среднего; свечение — числа прогноза.";

        // Стол: 0 (и 00) слева, дальше 12 колонок по 3 числа, как на настоящем столе.
        TableGrid.Children.Clear();
        TableGrid.ColumnDefinitions.Clear();
        TableGrid.RowDefinitions.Clear();
        TableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        for (int c = 0; c < 12; c++) TableGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int row = 0; row < 3; row++) TableGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });

        var predicted = top.Select(p => p.Number).ToHashSet();
        double expected = spins.Count / (double)pockets;
        Border Make(int n) => Cell(n, counts[n], spins.Count, pockets, expected, predicted, period);

        if (_settings.Wheel == WheelType.American)
        {
            var zeros = new UniformGrid { Rows = 2 };
            zeros.Children.Add(Make(0));
            zeros.Children.Add(Make(Wheel.DoubleZero));
            Grid.SetRowSpan(zeros, 3);
            TableGrid.Children.Add(zeros);
        }
        else
        {
            var zero = Make(0);
            Grid.SetRowSpan(zero, 3);
            TableGrid.Children.Add(zero);
        }
        for (int c = 1; c <= 12; c++)
        for (int row = 0; row < 3; row++)
        {
            var cell = Make(3 * c - row);
            Grid.SetColumn(cell, c);
            Grid.SetRow(cell, row);
            TableGrid.Children.Add(cell);
        }
    }

    private void Scope_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.TableScope = (TableScope)Math.Max(0, ScopeBox.SelectedIndex);
        _settings.Save();
        Recompute();
    }

    private void ResetTable_Click(object sender, RoutedEventArgs e)
    {
        _settings.TableMark = DateTimeOffset.Now;
        _settings.TableScope = TableScope.SinceMark;
        _settings.Save();
        _loading = true;
        ScopeBox.SelectedIndex = (int)TableScope.SinceMark;
        _loading = false;
        Recompute();
    }

    private void AddKpi(string title, string value, string? sub = null)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        p.Children.Add(Visuals.Label(title, 10.5, Visuals.Muted, FontWeights.SemiBold));
        p.Children.Add(Visuals.Label(value, 22, Visuals.Text, FontWeights.Bold));
        if (sub is not null) p.Children.Add(Visuals.Label(sub, 11, Visuals.Dim));
        KpiGrid.Children.Add(p);
    }

    private static Border Cell(int n, int count, int total, int pockets, double expected, HashSet<int> predicted, bool period)
    {
        double ratio = expected > 0 ? count / expected : 0;
        bool isPred = predicted.Contains(n);
        bool missing = period && total > 0 && count == 0;   // за период ещё не выпадало
        bool hot = !period && total >= pockets && ratio >= 1.3;

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var num = Visuals.Label(Wheel.Label(n), 15, Brushes.White, FontWeights.Bold);
        num.HorizontalAlignment = HorizontalAlignment.Center;
        num.TextWrapping = TextWrapping.NoWrap;
        var cnt = Visuals.Label(missing ? "—" : count.ToString(), 10.5, new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)));
        cnt.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(num);
        stack.Children.Add(cnt);

        bool gold = isPred || hot || missing;
        var border = new Border
        {
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            Background = Visuals.ChipFill(n),
            BorderBrush = gold ? Visuals.Gold : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(isPred || missing ? 2.5 : hot ? 1.5 : 1),
            Opacity = period && total > 0 && !missing && !isPred ? 0.35 : 1,
            Child = stack,
            ToolTip = missing ? $"{Wheel.Label(n)}: за этот период ещё не выпадало" : $"{Wheel.Label(n)}: выпало {count} раз",
        };
        if (isPred)
            border.Effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color = Visuals.GoldColor, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.9 };
        return border;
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

    private async Task CheckUpdateAsync()
    {
        var info = await Updater.CheckAsync();
        if (info is null) return;
        _update = info;
        UpdateButton.Content = $"⬇  Обновить до {info.Tag}";
        UpdateButton.Visibility = Visibility.Visible;
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_update is null) return;
        UpdateButton.IsEnabled = false;
        try
        {
            if (_tracker.Running) _tracker.Stop();
            var progress = new Progress<double>(p => UpdateButton.Content = $"Скачиваю… {p * 100:0}%");
            await Updater.InstallAsync(_update, progress);
            Close(); // новая версия уже запущена; данные остаются в %APPDATA%
        }
        catch (Exception ex)
        {
            UpdateButton.IsEnabled = true;
            UpdateButton.Content = $"⬇  Обновить до {_update.Tag}";
            MessageBox.Show(this, "Не удалось обновиться: " + ex.Message +
                "\n\nМожно скачать вручную на странице релизов GitHub.", "Обновление",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ResetData_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Стереть ВСЕ записанные прокруты и гипотезы и начать с нуля?\n\nКопия старых записей останется в папке backups.",
                "Стереть записи", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _hypotheses.Clear();
        JsonFile.Save(AppSettings.HypothesesPath, _hypotheses);
        _tracker.ResetAll();
    }

    private void ImportFriend_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Файл с записями друга",
            Filter = "CSV (*.csv)|*.csv|Все файлы (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var r = _tracker.ImportFriend(dlg.FileName, apply: false);
            string text = $"В файле чисел: {r.Total}" + (r.BadRows > 0 ? $" (не прочитано строк: {r.BadRows})" : "") +
                          $"\nУже есть у вас (совпали): {r.Duplicates}" +
                          (r.Conflicts > 0 ? $"\nТот же прокрут, но число другое (пропускаем): {r.Conflicts}" : "") +
                          $"\n\nБудет добавлено: {r.ToAdd.Count} в {r.Sessions} отдельных сессиях.";
            if (r.ToAdd.Count == 0)
            {
                MessageBox.Show(this, text + "\n\nНовых чисел нет — всё уже записано.", "Импорт", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(this, text + "\n\nДобавить? Копия текущих записей сохранится в backups.", "Импорт записей друга",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _tracker.ImportFriend(dlg.FileName, apply: true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось прочитать файл: " + ex.Message, "Импорт", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Сбросить настройки (область, режимы, окошко) к стандартным для GTA 5 RP?",
                "Сбросить настройки", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (_tracker.Running) { _tracker.Stop(); UpdateButtons(); }
        _settings.ResetToDefaults();
        _settings.Save();
        LoadControls();
        RegionText.Text = "Область не выбрана";
        PlaceOverlay();
        _tracker.ApplySettings();
        Recompute();
    }

    private void SaveDebug_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReading is null) { StatusText.Text = "Сначала нажмите «Старт», чтобы программа сделала хотя бы один снимок."; return; }
        var dir = Path.Combine(AppSettings.DataDir, "debug", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        Directory.CreateDirectory(dir);
        SavePng(_lastReading.Raw, Path.Combine(dir, "screen.png"));
        SavePng(_lastReading.Preview, Path.Combine(dir, "seen.png"));
        File.WriteAllText(Path.Combine(dir, "info.txt"),
            $"Режим: {_settings.Mode}\nОбласть: {_settings.Region}\nКолесо: {_settings.Wheel}\nOCR: {_lastReading.RawText}\n");
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private static void SavePng(System.Windows.Media.Imaging.BitmapSource src, string path)
    {
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.DataDir) { UseShellExecute = true });
    }
}
