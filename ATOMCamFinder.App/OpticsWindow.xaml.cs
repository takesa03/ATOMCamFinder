using System.Globalization;
using System.Windows;
using ATOMCamFinder.Core.Finder;

namespace ATOMCamFinder.App;

/// <summary>メイン鏡筒とカメラ（アイピース）の組み合わせを編集する。</summary>
public partial class OpticsWindow : Window
{
    private bool _loading;

    public List<OpticsPreset> Presets { get; }
    public int SelectedIndex => PresetList.SelectedIndex;
    public double AtomArcminPerPixel { get; private set; }

    public OpticsWindow(IEnumerable<OpticsPreset> presets, int selected, double atomArcminPerPixel)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);

        // 編集はコピーに対して行い、OK のときだけ戻す
        Presets = presets.Select(p => p.Clone()).ToList();
        if (Presets.Count == 0) Presets.Add(new OpticsPreset { Name = "400mm + APS-C" });
        AtomArcminPerPixel = atomArcminPerPixel;

        _loading = true;
        AtomScaleBox.Text = Format(atomArcminPerPixel);
        RefreshList(Math.Clamp(selected, 0, Presets.Count - 1));
        _loading = false;
        LoadFields();
    }

    private OpticsPreset? Current => PresetList.SelectedIndex >= 0 ? Presets[PresetList.SelectedIndex] : null;

    private void RefreshList(int select)
    {
        bool old = _loading;
        _loading = true;
        PresetList.ItemsSource = null;
        PresetList.ItemsSource = Presets;
        PresetList.SelectedIndex = select;
        _loading = old;
    }

    private void PresetList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_loading) LoadFields();
    }

    private void LoadFields()
    {
        var p = Current;
        if (p == null) return;
        _loading = true;
        NameBox.Text = p.Name;
        CameraRadio.IsChecked = p.Kind == OpticsKind.Camera;
        EyepieceRadio.IsChecked = p.Kind == OpticsKind.Eyepiece;
        FocalBox.Text = Format(p.FocalLengthMm);
        SensorWBox.Text = Format(p.SensorWidthMm);
        SensorHBox.Text = Format(p.SensorHeightMm);
        EpFocalBox.Text = Format(p.EyepieceFocalMm);
        AfovBox.Text = Format(p.ApparentFovDeg);
        RotationBox.Text = Format(p.RotationDeg);
        _loading = false;
        UpdateView();
    }

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var p = Current;
        if (p == null) return;

        string oldName = p.Name;
        p.Name = NameBox.Text.Trim().Length > 0 ? NameBox.Text.Trim() : "名前なし";
        p.Kind = EyepieceRadio.IsChecked == true ? OpticsKind.Eyepiece : OpticsKind.Camera;
        if (TryParse(FocalBox.Text, out var v)) p.FocalLengthMm = v;
        if (TryParse(SensorWBox.Text, out v)) p.SensorWidthMm = v;
        if (TryParse(SensorHBox.Text, out v)) p.SensorHeightMm = v;
        if (TryParse(EpFocalBox.Text, out v)) p.EyepieceFocalMm = v;
        if (TryParse(AfovBox.Text, out v)) p.ApparentFovDeg = v;
        if (TryParse(RotationBox.Text, out v)) p.RotationDeg = v;
        if (TryParse(AtomScaleBox.Text, out v) && v > 0) AtomArcminPerPixel = v;

        if (oldName != p.Name) PresetList.Items.Refresh();
        UpdateView();
    }

    /// <summary>種類に合わせて入力欄を出し分け、計算した画角を表示する。</summary>
    private void UpdateView()
    {
        var p = Current;
        if (p == null) return;
        bool cam = p.Kind == OpticsKind.Camera;
        var camVis = cam ? Visibility.Visible : Visibility.Collapsed;
        var epVis = cam ? Visibility.Collapsed : Visibility.Visible;
        SensorLabel.Visibility = SensorPanel.Visibility = camVis;
        RotationLabel.Visibility = RotationBox.Visibility = camVis;
        EpLabel.Visibility = EpFocalBox.Visibility = epVis;
        AfovLabel.Visibility = AfovBox.Visibility = epVis;

        var (w, h) = FovGeometry.MainFov(p);
        var (wPx, hPx) = FovGeometry.MainFovPixels(p, AtomArcminPerPixel);
        ResultText.Text = cam
            ? $"画角 {FovGeometry.FormatAngle(w)} × {FovGeometry.FormatAngle(h)}\nATOM Cam の画面上で 約 {wPx:0} × {hPx:0} 画素"
            : $"実視界 {FovGeometry.FormatAngle(w)}（倍率 {p.FocalLengthMm / Math.Max(p.EyepieceFocalMm, 0.1):0} 倍）\nATOM Cam の画面上で 直径 約 {wPx:0} 画素";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        Presets.Add(new OpticsPreset());
        RefreshList(Presets.Count - 1);
        LoadFields();
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } p) return;
        var copy = p.Clone();
        copy.Name = p.Name + " のコピー";
        Presets.Add(copy);
        RefreshList(Presets.Count - 1);
        LoadFields();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Presets.Count <= 1 || PresetList.SelectedIndex < 0) return;
        int i = PresetList.SelectedIndex;
        Presets.RemoveAt(i);
        RefreshList(Math.Min(i, Presets.Count - 1));
        LoadFields();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private static string Format(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool TryParse(string s, out double v) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)
        || double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out v);
}
