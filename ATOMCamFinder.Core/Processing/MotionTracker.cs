using OpenCvSharp;

namespace ATOMCamFinder.Core.Processing;

/// <summary>1 フレームの追跡の結果。</summary>
/// <param name="Dx">基準の画像からのずれ（元の解像度の画素、右が正）。</param>
/// <param name="Dy">同じく下が正。</param>
/// <param name="Response">位相相関の強さ（0〜1。小さいと当てにならない）。</param>
/// <param name="Reliable">ずれを信用してよいか。</param>
public readonly record struct TrackResult(double Dx, double Dy, double Response, bool Reliable);

/// <summary>
/// 画面全体の平行移動を位相相関（<see cref="Cv2.PhaseCorrelate"/>）で求める。
/// </summary>
/// <remarks>
/// - 縮小（既定 1/4、面積平均なので暗い星も残る）してから、背景のむら（ぼかした画像）を引いて星だけにし、
///   基準の画像との平行移動を求める。1080p で 1 フレーム 1〜2ms 程度。
/// - 基準は「平均画像」（ノイズが少ないので相関が安定する）。平均がまだ無いときは最初のフレーム。
/// - ATOM Cam が映像に焼き込む日時やロゴ（下端）は動かないので、ずれを 0 に引っ張る。下端の帯は使わない。
/// - 回転は扱わない（経緯台の視野回転は小さいので、平均を貯め直すことで逃がす）。
/// </remarks>
public sealed class MotionTracker : IDisposable
{
    private readonly int _scale;
    private readonly double _useHeightRatio;
    private Mat? _reference;   // 縮小・背景を引いた基準（CV_32FC1）
    private Mat? _window;      // ハニング窓
    private int _fullWidth, _fullHeight;

    /// <param name="scale">縮小率の逆数（4 なら 1/4）。</param>
    /// <param name="useHeightRatio">上から何割の高さを使うか（下端の文字を避ける）。</param>
    public MotionTracker(int scale = 4, double useHeightRatio = 0.88)
    {
        _scale = scale;
        _useHeightRatio = useHeightRatio;
    }

    /// <summary>この値より相関が弱ければ当てにしない。</summary>
    public double MinResponse { get; set; } = 0.04;

    public bool HasReference => _reference != null;

    /// <summary>基準を捨てる（次の <see cref="SetReference"/> まで追跡しない）。</summary>
    public void Clear()
    {
        _reference?.Dispose();
        _reference = null;
    }

    /// <summary>基準の画像を決める（8bit か 32bit 小数、元の解像度）。</summary>
    public void SetReference(Mat image)
    {
        var prepared = Prepare(image);
        _reference?.Dispose();
        _reference = prepared;
    }

    /// <summary>基準からの、このフレームのずれを求める。基準が無ければ信用できない結果を返す。</summary>
    public TrackResult Track(Mat frame)
    {
        if (_reference == null) return new TrackResult(0, 0, 0, false);
        using var cur = Prepare(frame);
        if (cur.Size() != _reference.Size()) return new TrackResult(0, 0, 0, false);

        if (_window == null || _window.Size() != cur.Size())
        {
            _window?.Dispose();
            _window = new Mat();
            Cv2.CreateHanningWindow(_window, cur.Size(), MatType.CV_32FC1);
        }

        var shift = Cv2.PhaseCorrelate(_reference, cur, _window, out double response);
        double dx = shift.X * _scale;
        double dy = shift.Y * _scale;
        bool reliable = response >= MinResponse && !double.IsNaN(dx) && !double.IsNaN(dy);
        return new TrackResult(dx, dy, response, reliable);
    }

    /// <summary>縮小し、下端の帯を除き、背景のむらを引く（CV_32FC1）。</summary>
    private Mat Prepare(Mat image)
    {
        _fullWidth = image.Width;
        _fullHeight = image.Height;
        int useH = (int)(image.Height * _useHeightRatio) / _scale * _scale;
        int useW = image.Width / _scale * _scale;
        using var roi = new Mat(image, new Rect(0, 0, useW, useH));

        using var f = new Mat();
        roi.ConvertTo(f, MatType.CV_32FC1);
        var small = new Mat();
        Cv2.Resize(f, small, new Size(useW / _scale, useH / _scale), 0, 0, InterpolationFlags.Area);

        using var bg = new Mat();
        Cv2.GaussianBlur(small, bg, new Size(0, 0), 6);
        Cv2.Subtract(small, bg, small);
        // 暗い側（負）は捨てて星だけにする（背景のノイズの影響を減らす）
        Cv2.Max(small, 0.0, small);
        return small;
    }

    public void Dispose()
    {
        _reference?.Dispose();
        _window?.Dispose();
    }
}
