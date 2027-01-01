using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using IMChg.Common;
using IMChg.Conversion;
using System.ComponentModel;
using System.Diagnostics;

namespace IMChg.Views;

/// <summary>進行状況の画面の、フォルダか圧縮ファイルの 1 行</summary>
public sealed class UnitRow : INotifyPropertyChanged
{
    private static readonly IBrush Waiting = Brush.Parse("#777777"), Running = Brush.Parse("#4CA0E0"), Completed = Brush.Parse("#5CD69A"), Failed = Brush.Parse("#FF7A7A");

    private readonly WorkUnit _unit;
    private (int Done, UnitState State) _shown;

    internal UnitRow(WorkUnit unit)
    {
        _unit = unit;
        Total = unit.Items.Count;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path => _unit.Path;
    public int Total { get; }
    public int Done => _shown.Done;
    public string CountText => $"{_shown.Done:#,0} / {Total:#,0}";
    internal UnitState State => _shown.State;

    private bool IsFailed => _shown.State == UnitState.Done && _unit.Status == ItemStatus.Failed;
    public string Mark => IsFailed ? "✕" : _shown.State switch { UnitState.Done => "✓", UnitState.Running => "▶", _ => "・" };
    public IBrush MarkBrush => IsFailed ? Failed : _shown.State switch { UnitState.Done => Completed, UnitState.Running => Running, _ => Waiting };

    internal void Update()
    {
        var current = (Volatile.Read(ref _unit.DoneCount), _unit.State);
        if (current == _shown)
            return;
        _shown = current;
        PropertyChanged?.Invoke(this, new(null));
    }
}

/// <summary>
/// 変換の進行状況を表示する画面
/// </summary>
public partial class WindowProgress : Window
{
    private readonly ConversionProgress _progress = new(1, 1, 1);
    private readonly Action _cancel = () => { };
    private readonly List<UnitRow> _rows = [];
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private (TimeSpan Time, int Count) _lastSpeed;
    private int _firstUnfinished;
    private bool _isFinished;

    /// <summary>デザイン画面用</summary>
    public WindowProgress() => InitializeComponent();

    internal WindowProgress(ConversionPlan plan, ConversionProgress progress, Action cancel) : this()
    {
        _progress = progress;
        _cancel = cancel;
        _rows = [.. plan.Units.Select(x => new UnitRow(x))];
        unitList.ItemsSource = _rows;
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    internal void Refresh()
    {
        var (done, converted, skipped, failed) = (_progress.DoneCount, _progress.ConvertedCount, _progress.SkippedCount, _progress.FailedCount);
        var doneBytes = Interlocked.Read(ref _progress.DoneBytes);
        // 時間は件数よりファイルの大きさに近いため、サイズで計算する
        var ratio = _progress.TotalBytes > 0 ? Math.Min(1, (double)doneBytes / _progress.TotalBytes) : 0;
        var elapsed = _watch.Elapsed;

        progressBar.Value = ratio;
        percentText.Text = $"{Math.Floor(ratio * 100)}%";
        Title = $"変換中 {percentText.Text}";
        countText.Text = $"{done:#,0} / {_progress.TotalCount:#,0} 件（{SizeText.Format(doneBytes)} / {SizeText.Format(_progress.TotalBytes)}）";
        timeText.Text = SizeText.Format(elapsed) + " / " +
            (ratio > 0.01 && elapsed.TotalSeconds > 1 ? SizeText.Format(elapsed * ((1 - ratio) / ratio)) : "--:--");
        var (bytesIn, bytesOut) = (Interlocked.Read(ref _progress.ConvertedBytesIn), Interlocked.Read(ref _progress.ConvertedBytesOut));
        savedText.Text = SizeText.Format(bytesIn - bytesOut) + (bytesIn > 0 ? $"（-{(bytesIn - bytesOut) * 100.0 / bytesIn:0}%）" : "");
        statusCountText.Text = $"{converted:#,0} / {skipped:#,0} / {failed:#,0}";

        if ((elapsed - _lastSpeed.Time).TotalSeconds >= 0.5)
        {
            speedGraph.Add((done - _lastSpeed.Count) / (elapsed - _lastSpeed.Time).TotalSeconds);
            _lastSpeed = (elapsed, done);
        }
        speedText.Text = $"{done / Math.Max(0.1, elapsed.TotalSeconds):0.0} 件/秒";

        var current = _progress.Current.OfType<PlanItem>().ToList();
        if (current.Count > 0)
            folderText.Text = current[0].Unit.Path;
        threadsText.Text = $"変換しているファイル（{current.Count} / {_progress.Current.Length} スレッド）";
        currentText.Text = string.Join("\n", current.Select(x => x.DisplayName));

        foreach (var row in _rows)
            row.Update();

        // 処理している所が見えるようにする
        var first = _firstUnfinished;
        while (first < _rows.Count - 1 && _rows[first].State == UnitState.Done)
            first++;
        if (first != _firstUnfinished)
        {
            _firstUnfinished = first;
            unitList.ScrollIntoView(Math.Min(first + 3, _rows.Count - 1));
        }
    }

    /// <summary>変換が終わったので閉じる</summary>
    internal void Finish()
    {
        _isFinished = true;
        _timer.Stop();
        Close();
    }

    private void Cancel()
    {
        if (!cancelButton.IsEnabled)
            return;
        cancelButton.IsEnabled = false;
        cancelButton.Content = "中断中…";
        _cancel();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Cancel();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // ×ボタンは、中断と同じにする。変換中のものが終わると閉じる
        if (!_isFinished)
        {
            e.Cancel = true;
            Cancel();
        }
        base.OnClosing(e);
    }
}
