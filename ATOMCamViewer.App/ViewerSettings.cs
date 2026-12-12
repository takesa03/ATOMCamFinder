using System.IO;
using System.Text.Json;
using ATOMCamFinder.Core;

namespace ATOMCamViewer.App;

/// <summary>1 台のカメラの設定。</summary>
public sealed class CameraConfig
{
    public string Name { get; set; } = "カメラ";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool UseFfmpeg { get; set; } = true;
    public bool UseTcp { get; set; } = true;
    public bool LowLatency { get; set; } = true;

    /// <summary>カラーのまま受けて表示するか（オフなら白黒にして軽くする）。</summary>
    public bool Color { get; set; } = true;

    /// <summary>受け取る映像の高さ（1080 = 元の大きさ、540・360 = ffmpeg で縮小して軽くする）。</summary>
    public int ReceiveHeight { get; set; } = 540;

    /// <summary>平均を表示するか。</summary>
    public bool ShowStack { get; set; }
    public double StackSeconds { get; set; } = 2;


    public double BlackLevel { get; set; } = 0;
    public double WhiteLevel { get; set; } = 255;
    public double Gamma { get; set; } = 1.0;

    public override string ToString() => Enabled ? Name : Name + "（無効）";
}

/// <summary>ATOMCamViewer の設定（exe と同じフォルダの viewer.json、プロファイル指定時は viewer.名前.json）。</summary>
public sealed class ViewerSettings
{
    public List<CameraConfig> Cameras { get; set; } = [];

    /// <summary>画面割り（1・4・9）。</summary>
    public int Layout { get; set; } = 4;
    public int Page { get; set; }
    public string FfmpegPath { get; set; } = "";

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 760;
    public bool WindowMaximized { get; set; }

    public static string FilePath => Path.Combine(AppPaths.DataDirectory,
        AppPaths.Profile.Length == 0 ? "viewer.json" : $"viewer.{AppPaths.Profile}.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static ViewerSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<ViewerSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new();
        }
        catch
        {
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
        }
        return new();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 書けない場所に置かれていても動作は続ける。
        }
    }
}
