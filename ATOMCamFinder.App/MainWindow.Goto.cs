using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ATOMCamFinder.Core.Astrometry;
using ATOMCamFinder.Core.Finder;

namespace ATOMCamFinder.App;

/// <summary>天体名からの導入アシスト。画面の中ならその位置に印、外なら中心から方向の矢印を出す。</summary>
public partial class MainWindow
{
    private static readonly Brush GotoBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x60, 0xFF)));

    private DeepSkyCatalog? _catalog;
    private string? _catalogPath;
    private SkyObject? _gotoObject;
    private Ellipse? _gotoRing;
    private Line? _gotoLine;
    private Polygon? _gotoHead;
    private string _gotoInfo = "";

    private void GotoBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { StartGoto(); e.Handled = true; }
    }

    private void Goto_Click(object sender, RoutedEventArgs e) => StartGoto();

    private void GotoClear_Click(object sender, RoutedEventArgs e)
    {
        _gotoObject = null;
        _gotoInfo = "";
    }

    private void StartGoto()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_settings.AstapPath) ?? "", "deep_sky.csv");
        if (_catalog == null || _catalogPath != path)
        {
            _catalog = DeepSkyCatalog.Load(path);
            _catalogPath = path;
        }
        if (_catalog == null)
        {
            _gotoObject = null;
            _gotoInfo = $"天体カタログが見つかりません: {path}";
            return;
        }

        var found = GotoAssist.Search(_catalog, GotoBox.Text);
        if (found.Count == 0)
        {
            _gotoObject = null;
            _gotoInfo = $"「{GotoBox.Text.Trim()}」が見つかりません";
            return;
        }
        _gotoObject = found[0];
        GotoBox.ToolTip = found.Count > 1
            ? "候補: " + string.Join("、", found.Select(o => o.ShortName))
            : null;
    }

    /// <summary>描画のたびに、導入先の印か矢印を今の位置に置く。</summary>
    private void UpdateGoto()
    {
        if (_gotoRing == null)
        {
            _gotoRing = new Ellipse { Stroke = GotoBrush };
            _gotoLine = new Line { Stroke = GotoBrush, StrokeDashArray = [6, 4] };
            _gotoHead = new Polygon { Fill = GotoBrush };
            GotoCanvas.Children.Add(_gotoLine);
            GotoCanvas.Children.Add(_gotoRing);
            GotoCanvas.Children.Add(_gotoHead);
        }

        var obj = _gotoObject;
        var fix = _fix;
        GotoHint? hint = null;
        Point t = TargetPoint;
        if (obj != null && fix != null)
        {
            var tf = ToFixCoords(fix, t);
            hint = GotoAssist.Compute(fix, tf.X, tf.Y, obj.RaDeg, obj.DecDeg, (int)SceneGrid.Width, (int)SceneGrid.Height);
        }

        if (obj == null)
        {
            _gotoRing.Visibility = _gotoLine!.Visibility = _gotoHead!.Visibility = Visibility.Collapsed;
            return;
        }
        if (hint is not { } h)
        {
            _gotoRing.Visibility = _gotoLine!.Visibility = _gotoHead!.Visibility = Visibility.Collapsed;
            _gotoInfo = fix == null
                ? $"導入 {obj.DisplayName}：位置の特定を待っています"
                : $"導入 {obj.DisplayName}：方向を求められません";
            return;
        }

        var tr = _stacker.Track;
        double shiftX = tr.TotalX - fix!.TotalX, shiftY = tr.TotalY - fix.TotalY;
        double scale = Math.Max(SceneGrid.Width / 1920.0, 0.25);
        string dist = FovGeometry.FormatAngle(h.DistanceDeg);

        _gotoLine!.StrokeThickness = 2 * scale;
        _gotoLine.X1 = t.X;
        _gotoLine.Y1 = t.Y;
        _gotoLine.Visibility = Visibility.Visible;

        double tipX, tipY;
        if (h.OnScreen)
        {
            double x = h.X + shiftX, y = h.Y + shiftY;
            double r = Math.Max(16 * scale, obj.MajorArcmin / Math.Max(_settings.AtomArcminPerPixel, 0.01) / 2);
            _gotoRing.Width = _gotoRing.Height = r * 2;
            _gotoRing.StrokeThickness = 2.5 * scale;
            Canvas.SetLeft(_gotoRing, x - r);
            Canvas.SetTop(_gotoRing, y - r);
            _gotoRing.Visibility = Visibility.Visible;
            _gotoLine.X2 = x;
            _gotoLine.Y2 = y;
            _gotoHead!.Visibility = Visibility.Collapsed;
            _gotoInfo = $"導入 {obj.DisplayName}：あと {dist}（画面の中、紫の丸）";
            return;
        }

        // 画面の外：中心から天体の方向へ矢印
        _gotoRing.Visibility = Visibility.Collapsed;
        double len = 260 * scale;
        tipX = t.X + h.DirX * len;
        tipY = t.Y + h.DirY * len;
        _gotoLine.X2 = tipX;
        _gotoLine.Y2 = tipY;
        double hs = 22 * scale, nx = -h.DirY, ny = h.DirX;
        _gotoHead!.Points = new PointCollection
        {
            new(tipX + h.DirX * hs, tipY + h.DirY * hs),
            new(tipX + nx * hs * 0.6, tipY + ny * hs * 0.6),
            new(tipX - nx * hs * 0.6, tipY - ny * hs * 0.6),
        };
        _gotoHead.Visibility = Visibility.Visible;
        _gotoInfo = $"導入 {obj.DisplayName}：あと {dist}（画面の外、矢印の方向）";
    }
}
