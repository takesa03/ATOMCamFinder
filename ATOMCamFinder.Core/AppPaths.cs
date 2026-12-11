using System.IO;

namespace ATOMCamFinder.Core;

/// <summary>
/// データの置き場所。設定・機材一覧・ログは exe と同じフォルダに置く。
/// 起動時に <c>--profile 名前</c> を付けると、設定・ログ・一時ファイルをその名前で分け、
/// 同じ exe を2つ起動して別々のカメラを扱えるようにする（機材一覧は共有）。
/// </summary>
public static class AppPaths
{
    /// <summary>プロファイル名（指定なしは空）。</summary>
    public static string Profile { get; } = ReadProfile(Environment.GetCommandLineArgs());

    /// <summary>exe のあるフォルダ。</summary>
    public static string DataDirectory { get; } = AppContext.BaseDirectory;

    /// <summary>以前の保存先（%APPDATA%\ATOMCamFinder）。初回だけ引き継ぎに使う。</summary>
    private static string OldDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ATOMCamFinder");

    public static string SettingsFile => InData(Profile.Length == 0 ? "settings.json" : $"settings.{Profile}.json", "settings.json");

    public static string EquipmentFile => InData("equipment.json", "equipment.json");

    public static string LogDirectory => Profile.Length == 0
        ? Path.Combine(DataDirectory, "logs")
        : Path.Combine(DataDirectory, "logs", Profile);

    /// <summary>一時ファイルのフォルダ（プロファイルごとに分ける）。</summary>
    public static string TempDirectory => Profile.Length == 0
        ? Path.Combine(Path.GetTempPath(), "ATOMCamFinder")
        : Path.Combine(Path.GetTempPath(), "ATOMCamFinder", "profile-" + Profile);

    /// <summary>exe 横のファイルを返す。まだ無く、以前の場所にあれば写して引き継ぐ。</summary>
    private static string InData(string name, string oldName)
    {
        string path = Path.Combine(DataDirectory, name);
        try
        {
            string old = Path.Combine(OldDirectory, oldName);
            if (!File.Exists(path) && File.Exists(old))
                File.Copy(old, path);
        }
        catch
        {
            // 引き継げなくても既定値で始められる。
        }
        return path;
    }

    private static string ReadProfile(string[] args)
    {
        string value = "";
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                value = a["--profile=".Length..];
            else if ((a.Equals("--profile", StringComparison.OrdinalIgnoreCase) || a.Equals("-p", StringComparison.OrdinalIgnoreCase))
                     && i + 1 < args.Length)
                value = args[++i];
        }
        // ファイル名に使える文字だけ残す。
        var bad = Path.GetInvalidFileNameChars();
        value = new string(value.Trim().Where(c => !bad.Contains(c) && c != '.').ToArray());
        return value;
    }
}
