using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ATOMCamFinder.Core.Astrometry;
using ATOMCamFinder.Core.Finder;
using Microsoft.Win32;

namespace ATOMCamFinder.App;

/// <summary>位置の特定（ASTAP を一定間隔でバックグラウンド実行）と、天体名の表示。</summary>
public partial class MainWindow
{
    private static readonly Brush StarLabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x90, 0xC8, 0xFF)));
    private static readonly Brush DsoLabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xD8, 0x60)));

    private SkySolveService _solver = null!;
    private volatile SkyFix? _fix;
    private SkyFix? _builtFix;
    private string _skyStatus = "";
    private string _skyInfo = "";

    private void InitSky()
    {
        _solver = new SkySolveService(_stacker)
        {
            AstapPath = _settings.AstapPath,
            IntervalSeconds = _settings.SolveIntervalSeconds,
        };
        _solver.StatusChanged += msg => _skyStatus = msg;
        _solver.Completed += fix => Dispatcher.BeginInvoke(() => OnSolved(fix));
        SolveCheck.IsChecked = _settings.SolveEnabled;
        LabelsCheck.IsChecked = _settings.ShowLabels;
    }

    private void Solve_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.SolveEnabled = SolveCheck.IsChecked == true;
        _settings.Save();
        ApplySolveEnabled();
    }

    /// <summary>接続中で「位置を特定」がオンなら解析を回す。</summary>
    private void ApplySolveEnabled()
    {
        if (_source != null && _settings.SolveEnabled)
        {
            _solver.FovHeightDegHint = _fix?.Wcs?.FieldHeightDeg ?? 1080 * _settings.AtomArcminPerPixel / 60;
            _solver.Start();
        }
        else
        {
            _solver.Stop();
            _skyStatus = "";
        }
    }

    private void StopSky()
    {
        _solver.Stop();
        _skyStatus = "";
        _fix = null;
        BuildSkyLabels();
    }

    private void SolveNow_Click(object sender, RoutedEventArgs e)
    {
        if (_source == null) return;
        if (!_solver.IsRunning)
        {
            SolveCheck.IsChecked = true;   // Solve_Changed で始まる
        }
        _solver.SolveNow();
    }

    private void Labels_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ShowLabels = LabelsCheck.IsChecked == true;
        _settings.Save();
        BuildSkyLabels();
    }

    private void AstapPath_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "astap_cli.exe を選んでください",
            Filter = "ASTAP|astap_cli.exe;astap.exe|実行ファイル|*.exe",
            FileName = _settings.AstapPath,
        };
        if (File.Exists(_settings.AstapPath)) dlg.InitialDirectory = System.IO.Path.GetDirectoryName(_settings.AstapPath);
        if (dlg.ShowDialog(this) != true) return;
        _settings.AstapPath = dlg.FileName;
        _settings.Save();
        _solver.AstapPath = dlg.FileName;
    }

    private void OnSolved(SkyFix fix)
    {
        if (_source == null) return;          // 切断した後に届いた結果は捨てる
        if (!fix.Result.Success || fix.Wcs == null) return;   // 失敗したときは前の結果を残す

        _fix = fix;
        _solver.FovHeightDegHint = fix.Wcs.FieldHeightDeg;

        // メイン鏡筒の中心での画素の大きさを実測値にする（広角レンズなので場所で違う）
        if (_settings.UseMeasuredScale)
        {
            var t = ToFixCoords(fix, TargetPoint);
            if (fix.LocalArcminPerPixel(t.X, t.Y) is { } scale && scale > 0.2 && scale < 20)
            {
                _settings.AtomArcminPerPixel = Math.Round(scale, 3);
                _settings.Save();
                UpdateOverlay();
            }
        }
        BuildSkyLabels();
    }

    /// <summary>今の画面の座標 → 解いた画像の座標。</summary>
    private Point ToFixCoords(SkyFix fix, Point p)
    {
        var tr = _stacker.Track;
        return new Point(p.X - (tr.TotalX - fix.TotalX), p.Y - (tr.TotalY - fix.TotalY));
    }

    /// <summary>天体名の印を作り直す（新しい結果・反転・表示の切り替えのとき）。位置は描画ごとに平行移動だけする。</summary>
    private void BuildSkyLabels()
    {
        LabelCanvas.Children.Clear();
        _builtFix = _fix;
        if (_builtFix is not { } fix || !_settings.ShowLabels) return;

        double scale = Math.Max(SceneGrid.Width / 1920.0, 0.25);
        double fontSize = 15 * scale;
        // 映像を反転しているときも、文字は読める向きにする
        var textFlip = new ScaleTransform(_settings.FlipHorizontal ? -1 : 1, _settings.FlipVertical ? -1 : 1);

        foreach (var a in fix.Result.Annotations)
        {
            bool star = a.Object.Kind == SkyObjectKind.Star;
            var brush = star ? StarLabelBrush : DsoLabelBrush;
            double r = star ? 9 * scale : Math.Max(8 * scale, a.MajorPx / 2);
            double rMinor = star ? r : Math.Max(8 * scale, a.MinorPx / 2);

            var ring = new Ellipse
            {
                Width = r * 2,
                Height = rMinor * 2,
                Stroke = brush,
                StrokeThickness = 1.2 * scale,
                Opacity = 0.8,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(star ? 0 : a.AngleDeg),
            };
            Canvas.SetLeft(ring, a.X - r);
            Canvas.SetTop(ring, a.Y - rMinor);
            LabelCanvas.Children.Add(ring);

            var text = new TextBlock
            {
                Text = a.Name,
                Foreground = brush,
                FontSize = fontSize,
                RenderTransformOrigin = new Point(0, 0),
                RenderTransform = textFlip,
            };
            // 反転したときは文字の起点も反転側にずれるので、それを見込んで置く
            double tx = _settings.FlipHorizontal ? a.X - r - 3 * scale : a.X + r + 3 * scale;
            double ty = _settings.FlipVertical ? a.Y + fontSize * 0.7 : a.Y - fontSize * 0.7;
            Canvas.SetLeft(text, tx);
            Canvas.SetTop(text, ty);
            LabelCanvas.Children.Add(text);
        }
        UpdateSky();
    }

    /// <summary>描画のたびに、天体名を画面の動きに合わせて動かし、中心の向いている方向を表示する。</summary>
    private void UpdateSky()
    {
        var fix = _fix;
        if (!ReferenceEquals(fix, _builtFix)) { BuildSkyLabels(); return; }

        if (fix == null)
        {
            _skyInfo = _gotoInfo.Length > 0 ? $"{_gotoInfo}    {_skyStatus}" : _skyStatus;
            return;
        }

        var tr = _stacker.Track;
        LabelShift.X = tr.TotalX - fix.TotalX;
        LabelShift.Y = tr.TotalY - fix.TotalY;

        var t = ToFixCoords(fix, TargetPoint);
        string where = fix.ImageToSky(t.X, t.Y) is { } sky
            ? $"中心 赤経 {FormatRa(sky.Ra)} 赤緯 {FormatDec(sky.Dec)}"
            : "";
        int age = (int)(DateTime.Now - fix.Time).TotalSeconds;
        _skyInfo = $"{where}（{age} 秒前に特定）" + (_skyStatus.Length > 0 ? $"  {_skyStatus}" : "");
        if (_gotoInfo.Length > 0) _skyInfo = $"{_gotoInfo}    {_skyInfo}";
    }

    private static string FormatRa(double deg)
    {
        double h = ((deg % 360) + 360) % 360 / 15;
        int hh = (int)h;
        double m = (h - hh) * 60;
        return $"{hh:00}h{m:00.0}m";
    }

    private static string FormatDec(double deg)
    {
        string sign = deg < 0 ? "−" : "+";
        double a = Math.Abs(deg);
        int d = (int)a;
        int m = (int)Math.Round((a - d) * 60);
        if (m == 60) { d++; m = 0; }
        return $"{sign}{d:00}°{m:00}′";
    }
}
