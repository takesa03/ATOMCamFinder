using System.Diagnostics;
using ATOMCamFinder.Core.Video;
using OpenCvSharp;

namespace ATOMCamViewer.App;

/// <summary>
/// 直近の数秒のフレームを平均する（カラーでも白黒でも）。固定したカメラ向けで、位置合わせはしない。
/// 0.5 秒ごとの区画に分けて足しておき、全体の合計から古い区画を引いていくので、毎フレームの計算は足し算と変換だけ。
/// 受信スレッドから <see cref="Add"/> を呼ぶ。
/// </summary>
internal sealed class FrameAverager : IDisposable
{
    private const double BucketSeconds = 0.5;

    private sealed class Bucket : IDisposable
    {
        public required Mat Sum;   // CV_16UC(ch)：255 × 250 枚まで
        public int Count;
        public long Start;
        public void Dispose() => Sum.Dispose();
    }

    private readonly Queue<Bucket> _closed = new();
    private Bucket? _current;
    private Mat? _total;           // CV_32SC(ch)：区画すべての合計
    private int _totalCount;
    private int _w, _h, _ch;
    private readonly Mat _avg = new();
    private volatile bool _resetRequested;

    /// <summary>平均する秒数（0.5〜3）。</summary>
    public double WindowSeconds { get; set; } = 2;

    public int FrameCount => _totalCount;
    public double Seconds { get; private set; }

    public void Reset() => _resetRequested = true;

    /// <summary>1 フレーム足して、今の平均（8bit、フレームと同じ並び）を <paramref name="dst"/> に書く。</summary>
    public void Add(GrayFrame f, byte[] dst)
    {
        var type16 = MatType.CV_16UC(f.Channels);
        var type32 = MatType.CV_32SC(f.Channels);
        if (_resetRequested || f.Width != _w || f.Height != _h || f.Channels != _ch)
        {
            _resetRequested = false;
            Clear();
            _w = f.Width; _h = f.Height; _ch = f.Channels;
            _total = new Mat(_h, _w, type32, Scalar.All(0));
        }

        using var src = Mat.FromPixelData(f.Height, f.Width, MatType.CV_8UC(f.Channels), f.Data);

        if (_current != null && (f.Timestamp - _current.Start >= BucketSeconds * Stopwatch.Frequency || _current.Count >= 250))
        {
            _closed.Enqueue(_current);
            _current = null;
        }
        _current ??= new Bucket { Sum = new Mat(_h, _w, type16, Scalar.All(0)), Start = f.Timestamp };

        Cv2.Add(_current.Sum, src, _current.Sum, null, type16.Value);
        Cv2.Add(_total!, src, _total!, null, type32.Value);
        _current.Count++;
        _totalCount++;

        // 窓からはみ出た古い区画を引く（今の区画を含めて窓の秒数ぶん残す）
        int keep = Math.Max(0, (int)Math.Round(WindowSeconds / BucketSeconds) - 1);
        while (_closed.Count > keep)
        {
            using var old = _closed.Dequeue();
            Cv2.Subtract(_total!, old.Sum, _total!, null, type32.Value);
            _totalCount -= old.Count;
        }

        long first = _closed.Count > 0 ? _closed.Peek().Start : _current.Start;
        Seconds = (f.Timestamp - first) / (double)Stopwatch.Frequency + 1.0 / 20;

        _total!.ConvertTo(_avg, MatType.CV_8UC(_ch), 1.0 / Math.Max(1, _totalCount));
        System.Runtime.InteropServices.Marshal.Copy(_avg.Data, dst, 0, Math.Min(dst.Length, _w * _h * _ch));
    }

    private void Clear()
    {
        while (_closed.Count > 0) _closed.Dequeue().Dispose();
        _current?.Dispose();
        _current = null;
        _total?.Dispose();
        _total = null;
        _totalCount = 0;
    }

    public void Dispose()
    {
        Clear();
        _avg.Dispose();
    }
}
