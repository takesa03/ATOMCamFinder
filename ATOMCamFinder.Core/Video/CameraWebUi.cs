using System.Diagnostics;

namespace ATOMCamFinder.Core.Video;

/// <summary>
/// ATOM Cam（atomcam_tools）の Web UI を開く。RTSP の URL と同じアドレスの http（80 番）にある。
/// </summary>
public static class CameraWebUi
{
    /// <summary>RTSP の URL から Web UI のアドレスを作る（ユーザー名・パスワード・ポート・パスは外す）。作れなければ null。</summary>
    public static string? UrlFromRtsp(string? rtspUrl)
    {
        if (string.IsNullOrWhiteSpace(rtspUrl)) return null;
        if (!Uri.TryCreate(rtspUrl.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
        string host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.Host.Trim('[', ']')}]" : uri.Host;
        return $"http://{host}/";
    }

    /// <summary>既定のブラウザで開く。開けたら true。</summary>
    public static bool Open(string? rtspUrl)
    {
        var url = UrlFromRtsp(rtspUrl);
        if (url == null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
