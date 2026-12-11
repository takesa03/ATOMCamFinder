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
        LoadEquipment();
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
        // 値が一覧の機材と同じなら、その機材を選んだ状態にする
        ScopeCombo.SelectedItem = _equipment.Scopes.FirstOrDefault(s => Math.Abs(s.FocalLengthMm - p.FocalLengthMm) < 0.05);
        CameraCombo.SelectedItem = _equipment.Cameras.FirstOrDefault(c =>
            Math.Abs(c.SensorWidthMm - p.SensorWidthMm) < 0.005 && Math.Abs(c.SensorHeightMm - p.SensorHeightMm) < 0.005);
        _loading = false;
        UpdateView();
    }

    // ---- 所有機材の一覧 ----

    private EquipmentCatalog _equipment = new();

    private void LoadEquipment()
    {
        _equipment = EquipmentCatalog.Load();
        ScopeCombo.ItemsSource = _equipment.Scopes;
        CameraCombo.ItemsSource = _equipment.Cameras;
    }

    private void ScopeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || ScopeCombo.SelectedItem is not ScopeItem s) return;
        FocalBox.Text = Format(s.FocalLengthMm);   // Field_Changed で反映される
        UpdateAutoName();
    }

    private void CameraCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || CameraCombo.SelectedItem is not CameraItem c) return;
        bool old = _loading;
        _loading = true;
        SensorWBox.Text = Format(c.SensorWidthMm);
        _loading = old;
        SensorHBox.Text = Format(c.SensorHeightMm);
        UpdateAutoName();
    }

    /// <summary>名前を「鏡筒 + カメラ」にする（名前を自分で付けたときは変えない）。</summary>
    private void UpdateAutoName()
    {
        if (Current is not { } p) return;
        string current = NameBox.Text.Trim();
        bool auto = current.Length == 0 || current == "名前なし" || current == _lastAutoName
                    || current == new OpticsPreset().Name || current == "400mm + APS-C";
        if (!auto) return;
        string scope = (ScopeCombo.SelectedItem as ScopeItem)?.Name ?? $"{p.FocalLengthMm:0}mm";
        string cam = p.Kind == OpticsKind.Camera
            ? StripNote((CameraCombo.SelectedItem as CameraItem)?.Name ?? $"{p.SensorWidthMm:0.#}×{p.SensorHeightMm:0.#}mm")
            : $"{p.EyepieceFocalMm:0.#}mm アイピース";
        _lastAutoName = $"{scope} + {cam}";
        NameBox.Text = _lastAutoName;
    }

    private string _lastAutoName = "";

    /// <summary>「SONY α7S（フルサイズ）」の括弧の補足を取る。</summary>
    private static string StripNote(string name)
    {
        int i = name.IndexOf('（');
        return i > 0 ? name[..i] : name;
    }

    private void EditEquipment_Click(object sender, RoutedEventArgs e)
    {
        _equipment.Save();   // 無ければ作る
        try { System.Diagnostics.Process.Start("notepad.exe", $"\"{EquipmentCatalog.FilePath}\""); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "機材の一覧"); }
    }

    private void ReloadEquipment_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        LoadEquipment();
        _loading = false;
        LoadFields();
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
