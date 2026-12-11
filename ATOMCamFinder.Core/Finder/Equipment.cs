using System.Text.Json;

namespace ATOMCamFinder.Core.Finder;

/// <summary>鏡筒（レデューサー・バローを付けた組み合わせは別の項目にする）。</summary>
public sealed class ScopeItem
{
    public string Name { get; set; } = "";
    public double FocalLengthMm { get; set; }
    public override string ToString() => $"{Name}（{FocalLengthMm:0.#}mm）";
}

/// <summary>カメラ（センサーの大きさ）。</summary>
public sealed class CameraItem
{
    public string Name { get; set; } = "";
    public double SensorWidthMm { get; set; }
    public double SensorHeightMm { get; set; }
    public override string ToString() => $"{Name}（{SensorWidthMm:0.##}×{SensorHeightMm:0.##}mm）";
}

/// <summary>
/// 所有している鏡筒とカメラの一覧。%APPDATA%\ATOMCamFinder\equipment.json に保存し、
/// 無ければ既定の一覧（telescope_manager の機材リストから作ったもの）で作る。ファイルを直接直してもよい。
/// </summary>
public sealed class EquipmentCatalog
{
    public List<ScopeItem> Scopes { get; set; } = [];
    public List<CameraItem> Cameras { get; set; } = [];

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ATOMCamFinder", "equipment.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static EquipmentCatalog Load()
    {
        try
        {
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize<EquipmentCatalog>(File.ReadAllText(FilePath), JsonOptions) is { } c
                && (c.Scopes.Count > 0 || c.Cameras.Count > 0))
                return c;
        }
        catch
        {
            // 壊れていたら既定に戻す（元のファイルは残す）
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
        }
        var d = CreateDefault();
        d.Save();
        return d;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>
    /// 既定の一覧。鏡筒は機材リストの焦点距離、カメラのセンサーはメーカー公表の大きさ
    /// （CMOS カメラは画素数 × 画素ピッチから計算）。
    /// </summary>
    public static EquipmentCatalog CreateDefault() => new()
    {
        Scopes =
        [
            new() { Name = "KASAI GS-200RC", FocalLengthMm = 1624 },
            new() { Name = "KASAI GS-200RC + 0.75x レデューサー", FocalLengthMm = 1218 },
            new() { Name = "MICROTECH RC6", FocalLengthMm = 1377 },
            new() { Name = "SVBONY MK105", FocalLengthMm = 1365 },
            new() { Name = "AcuterOptics MAK80", FocalLengthMm = 800 },
            new() { Name = "Kenko KEQ152x675", FocalLengthMm = 675 },
            new() { Name = "SkyWatcher BKP130", FocalLengthMm = 650 },
            new() { Name = "Kenko SE120", FocalLengthMm = 600 },
            new() { Name = "SVBONY SV503 80ED", FocalLengthMm = 560 },
            new() { Name = "SVBONY SV503 80ED + 0.75x レデューサー", FocalLengthMm = 420 },
            new() { Name = "MEADE ETX-70AT", FocalLengthMm = 350 },
            new() { Name = "ZWO Seestar S50", FocalLengthMm = 250 },
            new() { Name = "SkyWatcher EVO GUIDE 50ED II", FocalLengthMm = 240 },
            new() { Name = "Kenko MILTOL200", FocalLengthMm = 200 },
            new() { Name = "SVBONY SV535", FocalLengthMm = 105 },
        ],
        Cameras =
        [
            new() { Name = "SONY α7S（フルサイズ）", SensorWidthMm = 35.6, SensorHeightMm = 23.8 },
            new() { Name = "Canon EOS40D（APS-C）", SensorWidthMm = 22.2, SensorHeightMm = 14.8 },
            new() { Name = "Canon EOS7D（APS-C）", SensorWidthMm = 22.3, SensorHeightMm = 14.9 },
            new() { Name = "SONY ZV-E10（APS-C）", SensorWidthMm = 23.5, SensorHeightMm = 15.6 },
            new() { Name = "FUJIFILM X-T1（APS-C）", SensorWidthMm = 23.6, SensorHeightMm = 15.6 },
            new() { Name = "SVBONY SV571CC（IMX571・APS-C）", SensorWidthMm = 23.5, SensorHeightMm = 15.7 },
            new() { Name = "SVBONY SV405CC（IMX294・フォーサーズ）", SensorWidthMm = 19.2, SensorHeightMm = 13.1 },
            new() { Name = "SONY ZV-1（1型）", SensorWidthMm = 13.2, SensorHeightMm = 8.8 },
            new() { Name = "SVBONY SV705C（IMX585）", SensorWidthMm = 11.1, SensorHeightMm = 6.3 },
            new() { Name = "QHYCCD QHY5III462C（IMX462）", SensorWidthMm = 5.6, SensorHeightMm = 3.1 },
            new() { Name = "PlayerOne MARS-C II（IMX662）", SensorWidthMm = 5.6, SensorHeightMm = 3.1 },
            new() { Name = "SVBONY SV305（IMX290）", SensorWidthMm = 5.6, SensorHeightMm = 3.1 },
            new() { Name = "SVBONY SV905C（IMX462）", SensorWidthMm = 5.6, SensorHeightMm = 3.1 },
            new() { Name = "SVBONY SC715C（IMX715）", SensorWidthMm = 5.6, SensorHeightMm = 3.1 },
            new() { Name = "ZWO ASI120MM-mini（AR0130）", SensorWidthMm = 4.8, SensorHeightMm = 3.6 },
        ],
    };
}
