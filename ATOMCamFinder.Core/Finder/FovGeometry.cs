namespace ATOMCamFinder.Core.Finder;

/// <summary>メイン鏡筒の見え方の種類。</summary>
public enum OpticsKind
{
    /// <summary>カメラ（センサーの長方形）。</summary>
    Camera,

    /// <summary>アイピース（円形の視野）。</summary>
    Eyepiece,
}

/// <summary>メイン鏡筒とカメラ（またはアイピース）の組み合わせ。</summary>
public sealed class OpticsPreset
{
    public string Name { get; set; } = "新しい組み合わせ";
    public OpticsKind Kind { get; set; } = OpticsKind.Camera;

    /// <summary>鏡筒の焦点距離（mm、レデューサー等を含めた実効値）。</summary>
    public double FocalLengthMm { get; set; } = 400;

    /// <summary>センサーの幅・高さ（mm）。</summary>
    public double SensorWidthMm { get; set; } = 23.5;
    public double SensorHeightMm { get; set; } = 15.6;

    /// <summary>アイピースの焦点距離（mm）と見かけ視界（度）。</summary>
    public double EyepieceFocalMm { get; set; } = 20;
    public double ApparentFovDeg { get; set; } = 68;

    /// <summary>ATOM Cam の画面に対するカメラの回転（度、時計回り）。</summary>
    public double RotationDeg { get; set; }

    public OpticsPreset Clone() => (OpticsPreset)MemberwiseClone();

    public override string ToString() => Name;
}

/// <summary>画角の計算。</summary>
public static class FovGeometry
{
    /// <summary>メイン鏡筒の視野（度）。カメラなら幅と高さ、アイピースなら直径（幅＝高さ）。</summary>
    public static (double WidthDeg, double HeightDeg) MainFov(OpticsPreset p)
    {
        if (p.FocalLengthMm <= 0) return (0, 0);
        if (p.Kind == OpticsKind.Eyepiece)
        {
            // 実視界 ≒ 見かけ視界 ÷ 倍率（倍率 = 鏡筒の焦点距離 ÷ アイピースの焦点距離）
            if (p.EyepieceFocalMm <= 0) return (0, 0);
            double tfov = p.ApparentFovDeg * p.EyepieceFocalMm / p.FocalLengthMm;
            return (tfov, tfov);
        }

        double w = 2 * Math.Atan(p.SensorWidthMm / (2 * p.FocalLengthMm)) * 180 / Math.PI;
        double h = 2 * Math.Atan(p.SensorHeightMm / (2 * p.FocalLengthMm)) * 180 / Math.PI;
        return (w, h);
    }

    /// <summary>メイン鏡筒の視野を、ATOM Cam の画面上の大きさ（画素）にする。</summary>
    /// <param name="atomArcminPerPixel">ATOM Cam の画素スケール（分／画素、中心付近）。</param>
    public static (double WidthPx, double HeightPx) MainFovPixels(OpticsPreset p, double atomArcminPerPixel)
    {
        var (w, h) = MainFov(p);
        if (atomArcminPerPixel <= 0) return (0, 0);
        return (w * 60 / atomArcminPerPixel, h * 60 / atomArcminPerPixel);
    }

    /// <summary>角度を見やすく書く（1° 以上は度、それ未満は分）。</summary>
    public static string FormatAngle(double deg) =>
        deg >= 1 ? $"{deg:0.00}°" : $"{deg * 60:0.0}′";
}
