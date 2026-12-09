using System.Diagnostics;
using System.Threading.Channels;
using ATOMCamFinder.Core.Video;
using OpenCvSharp;

namespace ATOMCamFinder.Core.Processing;

/// <summary>平均画像を表示用に変換した結果。</summary>
public sealed class StackOutput
{
    public required byte[] Display { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int FrameCount { get; init; }
    public required double Seconds { get; init; }
    public required double ProcessMs { get; init; }
}

/// <summary>
/// 直近 N 秒のフレームの移動平均を、バックグラウンドのスレッドで作る。
/// </summary>
/// <remarks>
/// - 受信スレッドは <see cref="Post"/> で渡すだけ。キューは小さく、満杯なら古いフレームを捨てるので、
///   処理が遅れても受信・プレビューは待たされない。
/// - 0.5 秒ごとの「区画」（16bit の和）に足し込み、区画が閉じるたびに全体の和（32bit）へ足し、
///   窓から外れた区画を引く。1 フレームあたりの処理は足し算 1 回で、出力は 0.5 秒ごと。
///   ATOM Cam は約 1 秒ごとに基準フレームが変わるので、窓は 2 秒以上にする。
/// - 表示用の明るさの調整は平均（小数）のまま行い、最後に 8bit にする（暗い星の階調を残すため）。
/// </remarks>
public sealed class LiveStacker : IDisposable
{
    private const double BucketSeconds = 0.5;

    private readonly Channel<GrayFrame> _queue = Channel.CreateBounded<GrayFrame>(
        new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _task;

    private sealed class Bucket
    {
        public required Mat Sum;   // CV_16UC1
        public int Count;
        public long StartTimestamp;
    }

    private readonly Queue<Bucket> _closed = new();
    private readonly Stack<Mat> _pool = new();
    private Bucket? _current;
    private Mat? _total;            // CV_32SC1
    private int _totalCount;
    private int _width, _height;

    private readonly object _latestLock = new();
    private Mat? _latestAverage;    // CV_32FC1（0〜255）
    private int _latestCount;
    private double _latestSeconds;

    private volatile bool _resetRequested;
    private volatile bool _restretchRequested;
    private volatile int _windowBuckets = 3;
    private (double Black, double White, double Gamma) _stretch = (0, 255, 1);

    /// <summary>平均画像ができたとき（スタッカーのスレッドから呼ばれる）。</summary>
    public event EventHandler<StackOutput>? OutputReady;

    public LiveStacker()
    {
        _task = Task.Factory.StartNew(Run, TaskCreationOptions.LongRunning).Unwrap();
    }

    /// <summary>平均する秒数（0.5〜3）。</summary>
    public double WindowSeconds
    {
        get => _windowBuckets * BucketSeconds;
        set => _windowBuckets = Math.Clamp((int)Math.Round(value / BucketSeconds), 1, 6);
    }

    /// <summary>受信スレッドから呼ぶ。待たない。</summary>
    public void Post(GrayFrame frame) => _queue.Writer.TryWrite(frame);

    /// <summary>平均を捨てて貯め直す。</summary>
    public void Reset() => _resetRequested = true;

    /// <summary>表示用の明るさの調整を変える（次のフレームで描き直す）。</summary>
    public void SetStretch(double black, double white, double gamma)
    {
        _stretch = (black, Math.Max(white, black + 0.01), Math.Clamp(gamma, 0.1, 5));
        _restretchRequested = true;
    }

    /// <summary>直近の平均画像の写し（CV_32FC1、0〜255）。無ければ null。呼んだ側が Dispose する。</summary>
    public Mat? GetLatestAverage(out int frameCount, out double seconds)
    {
        lock (_latestLock)
        {
            frameCount = _latestCount;
            seconds = _latestSeconds;
            return _latestAverage?.Clone();
        }
    }

    private async Task Run()
    {
        var token = _cts.Token;
        try
        {
            await foreach (var frame in _queue.Reader.ReadAllAsync(token))
            {
                try
                {
                    Process(frame);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"LiveStacker: {ex}");
                    ClearAll();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            ClearAll();
            while (_pool.Count > 0) _pool.Pop().Dispose();
        }
    }

    private void Process(GrayFrame frame)
    {
        if (_resetRequested || frame.Width != _width || frame.Height != _height)
        {
            _resetRequested = false;
            ClearAll();
            _width = frame.Width;
            _height = frame.Height;
            _total = new Mat(_height, _width, MatType.CV_32SC1, Scalar.All(0));
        }

        // このフレームが今の区画の時間（0.5 秒）を過ぎていれば、区画を閉じてから新しい区画に入れる。
        // 16bit の和があふれないように、枚数でも区切る（255 × 257 = 65535）。
        bool emitted = false;
        if (_current != null)
        {
            double age = (frame.Timestamp - _current.StartTimestamp) / (double)Stopwatch.Frequency;
            if (age >= BucketSeconds || _current.Count >= 250)
            {
                long nextStart = _current.StartTimestamp + (long)(BucketSeconds * Stopwatch.Frequency);
                CloseBucket();
                Emit();
                emitted = true;
                // 区画の区切りを等間隔に保つ（途切れていたら今のフレームから始める）
                if (frame.Timestamp - nextStart < (long)(BucketSeconds * Stopwatch.Frequency))
                    _current = new Bucket { Sum = RentBucketMat(), StartTimestamp = nextStart };
            }
        }

        _current ??= new Bucket { Sum = RentBucketMat(), StartTimestamp = frame.Timestamp };

        using (var src = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC1, frame.Data))
        {
            Cv2.Add(_current.Sum, src, _current.Sum, null, MatType.CV_16UC1.Value);
        }
        _current.Count++;

        if (!emitted && _restretchRequested && _totalCount > 0)
            Emit();
    }

    private void CloseBucket()
    {
        var b = _current!;
        _current = null;
        using (var tmp = new Mat())
        {
            b.Sum.ConvertTo(tmp, MatType.CV_32SC1);
            Cv2.Add(_total!, tmp, _total!);
        }
        _totalCount += b.Count;
        _closed.Enqueue(b);

        while (_closed.Count > _windowBuckets)
        {
            var old = _closed.Dequeue();
            using (var tmp = new Mat())
            {
                old.Sum.ConvertTo(tmp, MatType.CV_32SC1);
                Cv2.Subtract(_total!, tmp, _total!);
            }
            _totalCount -= old.Count;
            ReturnBucketMat(old.Sum);
        }
    }

    private void Emit()
    {
        _restretchRequested = false;
        if (_total == null || _totalCount <= 0) return;

        long t0 = Stopwatch.GetTimestamp();

        var avg = new Mat();
        _total.ConvertTo(avg, MatType.CV_32FC1, 1.0 / _totalCount);
        double seconds = _closed.Count * BucketSeconds;

        byte[] display = StretchToBytes(avg, _stretch);

        Mat? old;
        lock (_latestLock)
        {
            old = _latestAverage;
            _latestAverage = avg;
            _latestCount = _totalCount;
            _latestSeconds = seconds;
        }
        old?.Dispose();

        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        OutputReady?.Invoke(this, new StackOutput
        {
            Display = display,
            Width = _width,
            Height = _height,
            FrameCount = _totalCount,
            Seconds = seconds,
            ProcessMs = ms,
        });
    }

    /// <summary>平均（小数）に黒・白・ガンマをかけて 8bit にする。</summary>
    private static byte[] StretchToBytes(Mat avg, (double Black, double White, double Gamma) s)
    {
        using var t = new Mat();
        // (v - black) / (white - black) を 0〜1 に収める
        avg.ConvertTo(t, MatType.CV_32FC1, 1.0 / (s.White - s.Black), -s.Black / (s.White - s.Black));
        Cv2.Max(t, 0.0, t);
        Cv2.Min(t, 1.0, t);
        if (Math.Abs(s.Gamma - 1.0) > 1e-3) Cv2.Pow(t, 1.0 / s.Gamma, t);

        using var u8 = new Mat();
        t.ConvertTo(u8, MatType.CV_8UC1, 255.0);
        var bytes = new byte[u8.Width * u8.Height];
        System.Runtime.InteropServices.Marshal.Copy(u8.Data, bytes, 0, bytes.Length);
        return bytes;
    }

    private Mat RentBucketMat()
    {
        if (_pool.Count > 0)
        {
            var m = _pool.Pop();
            m.SetTo(Scalar.All(0));
            return m;
        }
        return new Mat(_height, _width, MatType.CV_16UC1, Scalar.All(0));
    }

    private void ReturnBucketMat(Mat m)
    {
        if (m.Width == _width && m.Height == _height && _pool.Count < 4) _pool.Push(m);
        else m.Dispose();
    }

    private void ClearAll()
    {
        if (_current != null) { _current.Sum.Dispose(); _current = null; }
        while (_closed.Count > 0) _closed.Dequeue().Sum.Dispose();
        while (_pool.Count > 0) _pool.Pop().Dispose();
        _total?.Dispose();
        _total = null;
        _totalCount = 0;
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _cts.Cancel();
        try { _task.Wait(3000); } catch (AggregateException) { }
        lock (_latestLock)
        {
            _latestAverage?.Dispose();
            _latestAverage = null;
        }
        _cts.Dispose();
    }
}
