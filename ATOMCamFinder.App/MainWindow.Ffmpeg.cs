using System.IO;
using System.Windows;
using ATOMCamFinder.Core.Video;
using Microsoft.Win32;

namespace ATOMCamFinder.App;

public partial class MainWindow
{
    /// <summary>ffmpeg.exe の場所を選ぶ。キャンセルすると「自動で探す」に戻す。</summary>
    private void FfmpegPath_Click(object sender, RoutedEventArgs e)
    {
        string? current = FfmpegLocator.Locate(_settings.FfmpegPath);
        var dlg = new OpenFileDialog
        {
            Title = "ffmpeg.exe を選んでください（キャンセルで自動で探す）",
            Filter = "ffmpeg|ffmpeg.exe|実行ファイル|*.exe",
        };
        if (current != null)
        {
            dlg.InitialDirectory = Path.GetDirectoryName(current);
            dlg.FileName = Path.GetFileName(current);
        }

        if (dlg.ShowDialog(this) == true)
            _settings.FfmpegPath = dlg.FileName;
        else
            _settings.FfmpegPath = "";
        _settings.Save();

        string? found = FfmpegLocator.Locate(_settings.FfmpegPath);
        _status = found != null
            ? $"ffmpeg: {found}"
            : "ffmpeg.exe が見つかりません（winget install Gyan.FFmpeg で入れられます）";
    }
}
