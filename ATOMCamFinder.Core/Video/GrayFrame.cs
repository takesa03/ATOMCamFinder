namespace ATOMCamFinder.Core.Video;

/// <summary>
/// 受信した 1 フレーム（8bit グレースケール、上の行から、行の詰め物なし）。
/// 受け取った側は書き換えない（プレビューとバックグラウンド処理で共有するため）。
/// </summary>
public sealed class GrayFrame
{
    public required byte[] Data { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>1 画素のバイト数（1 = 輝度、3 = BGR のカラー）。</summary>
    public int Channels { get; init; } = 1;

    /// <summary>受信した順の通し番号（再接続しても続く）。</summary>
    public required long Sequence { get; init; }

    /// <summary>受信した時刻（<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>）。</summary>
    public required long Timestamp { get; init; }
}
