using System.IO;
using System.Text.Json;

namespace ATOMCamFinder.App;

/// <summary>設定（%APPDATA%\ATOMCamFinder\settings.json）。</summary>
public sealed class AppSettings
{
    public string RtspUrl { get; set; } = "rtsp://atomcam.local:8554/video0_unicast";
    public bool UseTcp { get; set; }
    public bool AutoConnect { get; set; }
    public bool LowLatency { get; set; }

    public bool ShowStack { get; set; } = true;
    public double StackSeconds { get; set; } = 1.5;
    public bool AlignStack { get; set; } = true;
    public bool RawWhileMoving { get; set; } = true;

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
