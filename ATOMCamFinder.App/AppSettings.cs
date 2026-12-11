using System.IO;
using System.Text.Json;

namespace ATOMCamFinder.App;

/// <summary>設定（%APPDATA%\ATOMCamFinder\settings.json）。</summary>
public sealed class AppSettings
{
    public string RtspUrl { get; set; } = "rtsp://atomcam.local:8554/video0_unicast";
    public bool UseTcp { get; set; }
    /// <summary>外部の ffmpeg.exe で受信する（見つからなければ OpenCV で受信）。</summary>
    public bool UseFfmpeg { get; set; } = true;
    /// <summary>ffmpeg.exe の場所。空ならアプリのフォルダ・PATH・winget の場所から探す。</summary>
    public string FfmpegPath { get; set; } = "";
    public bool AutoConnect { get; set; }
    public bool LowLatency { get; set; }

    public bool ShowStack { get; set; } = true;
    public double StackSeconds { get; set; } = 1.5;
    public bool RawWhileMoving { get; set; } = true;

    // ---- ファインダー ----

    /// <summary>メイン鏡筒とカメラ（アイピース）の組み合わせ。</summary>
    public List<ATOMCamFinder.Core.Finder.OpticsPreset> Presets { get; set; } = [];
    public int SelectedPreset { get; set; }

    /// <summary>ATOM Cam の画素スケール（分／画素、画面中心付近）。プレートソルブで実測したら置き換える。</summary>
    public double AtomArcminPerPixel { get; set; } = 3.2;

    /// <summary>メイン鏡筒の中心（ATOM Cam の画素）。NaN なら画面の中央。</summary>
    public double TargetX { get; set; } = double.NaN;
    public double TargetY { get; set; } = double.NaN;

    public bool ShowFov { get; set; } = true;
    public bool ShowZoom { get; set; } = true;
    /// <summary>クリックしたとき近くの星に吸着する（昼間に鉄塔などで合わせるときはオフ）。</summary>
    public bool SnapToStar { get; set; } = true;
    public double ZoomFactor { get; set; } = 4;
    public bool ZoomUsesStack { get; set; } = true;

    // 位置の特定（ASTAP）
    public bool SolveEnabled { get; set; } = true;
    public double SolveIntervalSeconds { get; set; } = 20;
    public bool ShowLabels { get; set; } = true;
    public string AstapPath { get; set; } = ATOMCamFinder.Core.Astrometry.AstapSolver.DefaultPath;
    /// <summary>位置の特定で ATOM Cam の画素スケールを実測値に置き換える。</summary>
    public bool UseMeasuredScale { get; set; } = true;

    public double BlackLevel { get; set; } = 0;
    public double WhiteLevel { get; set; } = 255;
    public double Gamma { get; set; } = 1.0;
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public bool WindowMaximized { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ATOMCamFinder", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new();
        }
        catch
        {
            // 壊れていたら既定値で始める。
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 保存できなくても動作は続ける。
        }
    }
}
