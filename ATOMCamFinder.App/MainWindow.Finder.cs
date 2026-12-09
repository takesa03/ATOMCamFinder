using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ATOMCamFinder.Core.Finder;

namespace ATOMCamFinder.App;

/// <summary>メイン画面のうち、ファインダーとしての表示（画角枠・中心・拡大窓）。</summary>
public partial class MainWindow
{
    private static readonly Brush FovBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x50, 0x50)));
    private static readonly Brush CrossBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x70, 0x70)));

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    /// <summary>選ばれている組み合わせ（無ければ既定のものを作る）。</summary>
    private OpticsPreset CurrentPreset
    {
        get
        {
            if (_settings.Presets.Count == 0)
            {
                _settings.Presets.Add(new OpticsPreset { Name = "400mm + APS-C" });
                _settings.SelectedPreset = 0;
            }
            _settings.SelectedPreset = Math.Clamp(_settings.SelectedPreset, 0, _settings.Presets.Count - 1);
            return _settings.Presets[_settings.SelectedPreset];
        }
    }

    /// <summary>メイン鏡筒の中心（ATOM Cam の画素）。未設定なら画面の中央。</summary>
    private Point TargetPoint
    {
        get
        {
            double w = SceneGrid.Width, h = SceneGrid.Height;
            double x = double.IsNaN(_settings.TargetX) ? w / 2 : _settings.TargetX;
            double y = double.IsNaN(_settings.TargetY) ? h / 2 : _settings.TargetY;
            return new Point(x, y);
        }
    }

    private void InitFinder()
    {
        ShowFovCheck.IsChecked = _settings.ShowFov;
        ShowZoomCheck.IsChecked = _settings.ShowZoom;
        ZoomSlider.Value = _settings.ZoomFactor;
        ZoomStackCheck.IsChecked = _settings.ZoomUsesStack;
    }

    private void FinderView_Changed(object sender, RoutedEventArgs e) => ApplyFinderView();

    private void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyFinderView();

    private void ApplyFinderView()
    {
        if (_loading) return;
        _settings.ShowFov = ShowFovCheck.IsChecked == true;
        _settings.ShowZoom = ShowZoomCheck.IsChecked == true;
        _settings.ZoomFactor = ZoomSlider.Value;
        _settings.ZoomUsesStack = ZoomStackCheck.IsChecked == true;
        UpdateOverlay();
    }

    private void OpticsButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpticsWindow(_settings.Presets, _settings.SelectedPreset, _settings.AtomArcminPerPixel) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _settings.Presets = dlg.Presets;
            _settings.SelectedPreset = dlg.SelectedIndex;
            _settings.AtomArcminPerPixel = dlg.AtomArcminPerPixel;
            _settings.Save();
            UpdateOverlay();
        }
    }

    /// <summary>画角枠・中心の印・拡大窓を描き直す（設定や画像の大きさが変わったとき）。</summary>
    private void UpdateOverlay()
    {
        if (_loading) return;
        var p = CurrentPreset;
        var (wDeg, hDeg) = FovGeometry.MainFov(p);
        var (wPx, hPx) = FovGeometry.MainFovPixels(p, _settings.AtomArcminPerPixel);
        var t = TargetPoint;

        PresetText.Text = $"{p.Name}  画角 {FovGeometry.FormatAngle(wDeg)}" +
                          (p.Kind == OpticsKind.Camera ? $"×{FovGeometry.FormatAngle(hDeg)}" : "（円）") +
                          $"  ATOM Cam {_settings.AtomArcminPerPixel:0.00}′/画素";

        // ---- 本画面 ----
        OverlayCanvas.Children.Clear();
        double scale = Math.Max(SceneGrid.Width / 1920.0, 0.25);   // 線の太さを画像の大きさに合わせる
        AddCross(OverlayCanvas, t, Math.Max(Math.Max(wPx, hPx) * 0.5 + 30 * scale, 40 * scale), 12 * scale, 2 * scale);
        if (_settings.ShowFov && wPx > 0)
            AddFov(OverlayCanvas, p, t, wPx, hPx, 2 * scale);

        // ---- 拡大窓 ----
        ZoomPanel.Visibility = _settings.ShowZoom ? Visibility.Visible : Visibility.Collapsed;
        double zoom = Math.Max(1, _settings.ZoomFactor);
        double size = ZoomGrid.Width / zoom;     // 拡大窓に映す範囲（ATOM Cam の画素）
        ZoomBrush.Viewbox = new Rect(t.X - size / 2, t.Y - size / 2, size, size);

        ZoomOverlay.Children.Clear();
        var zc = new Point(ZoomGrid.Width / 2, ZoomGrid.Height / 2);
        AddCross(ZoomOverlay, zc, ZoomGrid.Width / 2, 10, 1);
        if (_settings.ShowFov && wPx > 0)
            AddFov(ZoomOverlay, p, zc, wPx * zoom, hPx * zoom, 1.5);
        ZoomTitle.Text = $"メイン中心 ×{zoom:0}  （{FovGeometry.FormatAngle(size * _settings.AtomArcminPerPixel / 60)} 四方）";
    }

    /// <summary>中心の十字（真ん中は空けて、星を隠さない）。</summary>
    private static void AddCross(Canvas canvas, Point c, double arm, double gap, double thickness)
    {
        void Line(double x1, double y1, double x2, double y2) => canvas.Children.Add(new Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
            Stroke = CrossBrush, StrokeThickness = thickness, Opacity = 0.8,
        });
        Line(c.X - arm, c.Y, c.X - gap, c.Y);
        Line(c.X + gap, c.Y, c.X + arm, c.Y);
        Line(c.X, c.Y - arm, c.X, c.Y - gap);
        Line(c.X, c.Y + gap, c.X, c.Y + arm);
    }

    /// <summary>メイン鏡筒の視野（カメラは回転した長方形、アイピースは円）。</summary>
    private static void AddFov(Canvas canvas, OpticsPreset p, Point c, double wPx, double hPx, double thickness)
    {
        if (p.Kind == OpticsKind.Eyepiece)
        {
            var e = new Ellipse { Width = wPx, Height = wPx, Stroke = FovBrush, StrokeThickness = thickness };
            Canvas.SetLeft(e, c.X - wPx / 2);
            Canvas.SetTop(e, c.Y - wPx / 2);
            canvas.Children.Add(e);
            return;
        }

        double a = p.RotationDeg * Math.PI / 180;
        double cos = Math.Cos(a), sin = Math.Sin(a);
        var pts = new PointCollection();
        foreach (var (x, y) in new[] { (-1.0, -1.0), (1.0, -1.0), (1.0, 1.0), (-1.0, 1.0) })
        {
            double dx = x * wPx / 2, dy = y * hPx / 2;
            pts.Add(new Point(c.X + dx * cos - dy * sin, c.Y + dx * sin + dy * cos));
        }
        canvas.Children.Add(new Polygon { Points = pts, Stroke = FovBrush, StrokeThickness = thickness });

        // 上の辺の印（カメラの上がどちらかを示す）
        var top = new Point(c.X + (-hPx / 2 - 0) * -sin * 1, c.Y + (-hPx / 2) * cos);
        double tick = Math.Max(thickness * 4, 6);
        canvas.Children.Add(new Line
        {
            X1 = top.X, Y1 = top.Y,
            X2 = top.X + tick * sin, Y2 = top.Y - tick * cos,
            Stroke = FovBrush, StrokeThickness = thickness,
        });
    }
}
