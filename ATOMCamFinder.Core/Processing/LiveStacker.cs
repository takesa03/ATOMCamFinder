using System.Diagnostics;
using System.Threading.Channels;
using ATOMCamFinder.Core.Finder;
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

/// <summary>画面の動きの追跡の状態（スタッカーのスレッドが更新し、UI が読む）。</summary>
public sealed class TrackState
{
    /// <summary>今のフレームの、平均の基準からのずれ（画素）。</summary>
    public double OffsetX { get; init; }
    public double OffsetY { get; init; }

    /// <summary>接続してからの画面の動きの合計（画素）。平均を貯め直しても続く。</summary>
    public double TotalX { get; init; }
    public double TotalY { get; init; }

    public double Response { get; init; }
    public bool Reliable { get; init; }

    /// <summary>動いている（または貯め直した直後）。</summary>
    public bool Moving { get; init; }

    /// <summary>1 フレームあたりの動き（画素、なめらかにした値）。</summary>
    public double Speed { get; init; }

    public int ResetCount { get; init; }
    public double TrackMs { get; init; }
}

/// <summary>選んだ星の追跡の状態。</summary>
public sealed class StarState
{
    public bool Active { get; init; }

    /// <summary>今の画面での位置（画素）。</summary>
    public double X { get; init; }
    public double Y { get; init; }

    /// <summary>最後に平均画像で星の重心を確かめられたか（できなければ画面の動きから位置を予測しているだけ）。</summary>
    public bool Confirmed { get; init; }
    public double Snr { get; init; }

    /// <summary>星に吸着した（false ならクリックした点そのもの。昼間の鉄塔など、画面の動きだけで追う）。</summary>
    public bool Snapped { get; init; }

    /// <summary>選ぼうとしたが、近くに星が見つからなかった。</summary>
    public bool NotFound { get; init; }
}

/// <summary>
/// 直近 N 秒のフレームの移動平均を、バックグラウンドのスレッドで作る。画面の動きを追跡して位置を合わせてから足す。
/// </summary>
/// <remarks>
/// - 受信スレッドは <see cref="Post"/> で渡すだけ。キューは小さく、満杯なら古いフレームを捨てるので、
///   処理が遅れても受信・プレビューは待たされない。
/// - 0.5 秒ごとの「区画」（16bit の和）に足し込み、区画が閉じるたびに全体の和（32bit）へ足し、
///   窓から外れた区画を引く。出力は 0.5 秒ごと。
/// - 位置合わせ: <see cref="MotionTracker"/> で各フレームの「基準（平均を貯め始めたときの画面）」からのずれを求め、
///   逆向きにずらしてから足す。平均は基準の位置で貯め、出力するときに今の画面の位置へずらす。
/// - 1 フレームで大きく動いた・追跡できないフレームが続いた・基準から大きく離れた、のどれかで平均を貯め直す。
/// - 表示用の明るさの調整は平均（小数）のまま行い、最後に 8bit にする（暗い星の階調を残すため）。
/// </remarks>
public sealed class LiveStacker : IDisposable
{
    private const double BucketSeconds = 0.5;

    /// <summary>1 フレームでこれ以上動いたら貯め直す（画素）。</summary>
    private const double MaxStepPixels = 40;

    /// <summary>追跡できないフレームがこれだけ続いたら貯め直す。</summary>
    private const int MaxUnreliableFrames = 10;

    /// <summary>基準から画面の幅のこの割合以上離れたら貯め直す（端の欠けが大きくなるため）。</summary>
    private const double MaxOffsetRatio = 0.2;

    private readonly Channel<GrayFrame> _queue = Channel.CreateBounded<GrayFrame>(
        new BoundedChannelOptions(3) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _task;
    private readonly MotionTracker _tracker = new();

    private sealed class Bucket
    {
        public required Mat Sum;   // CV_16UC1
        public int Count;
        public long StartTimestamp;
    }

    private readonly Queue<Bucket> _closed = new();
    private readonly Stack<Mat> _pool = new();
    private Bucket? _current;
    private Mat? _total;            // CV_32SC1（基準の位置）
    private int _totalCount;
    private int _width, _height;

    private readonly object _latestLock = new();
    private double _latestTotX, _latestTotY;
    private Mat? _latestAverage;    // CV_32FC1（0〜255、今の画面の位置）
    private int _latestCount;
    private double _latestSeconds;

    // 追跡
    private double _offX, _offY;        // 今のフレームの基準からのずれ
    private double _baseX, _baseY;      // 貯め直すまでに動いた分の合計
    private double _speed;              // 1 フレームあたりの動き（なめらかにした値）
    private int _unreliable;
    private int _resetCount;
    private long _lastResetTimestamp;
    private volatile TrackState _trackState = new();

    // 選んだ星
    private const int StarSearchRadius = 30;   // クリックした位置から探す半径
    private const int StarRefineRadius = 10;   // 追跡中に重心を取り直す半径
    private readonly object _starLock = new();
    private (double X, double Y, bool Snap)? _starRequest;
    private bool _starSnap = true;
    private bool _starClearRequest;
    private bool _starActive;
    private double _starAnchorX, _starAnchorY;     // 最後に確かめた位置
    private double _starAnchorTotX, _starAnchorTotY; // そのときの画面の動きの合計
    private int _starMisses;
    private double _starSnr;
    private bool _starNotFound;
    private double _emitTotX, _emitTotY;           // 最新の平均画像を出したときの画面の動きの合計
    private volatile StarState _starState = new();

    private volatile bool _resetRequested;
    private volatile bool _restretchRequested;
    private volatile int _windowBuckets = 3;
    private volatile bool _alignEnabled = true;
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

    /// <summary>位置を合わせてから足すか（オフなら追跡はするが、ずらさずに足す）。</summary>
    public bool AlignEnabled
    {
        get => _alignEnabled;
        set => _alignEnabled = value;
    }

    /// <summary>直近の追跡の状態。</summary>
    public TrackState Track => _trackState;

    /// <summary>選んだ星の状態。</summary>
    public StarState Star => _starState;

    /// <summary>この位置（今の画面の画素）の近くの星を選ぶ（次のフレームで探す）。</summary>
    /// <param name="snap">true なら近くの星の重心に吸着する。false ならこの点をそのまま目標にし、画面の動きだけで追う。</param>
    public void SelectStar(double x, double y, bool snap = true)
    {
        lock (_starLock) { _starRequest = (x, y, snap); _starClearRequest = false; }
    }

    /// <summary>星の選択をやめる。</summary>
    public void ClearStar()
    {
        lock (_starLock) { _starRequest = null; _starClearRequest = true; }
        // フレームが来ない（切断中）ときもすぐ消えるように、状態はここでも消す
        _starState = new StarState();
    }

    /// <summary>受信スレッドから呼ぶ。待たない。</summary>
    public void Post(GrayFrame frame) => _queue.Writer.TryWrite(frame);

    /// <summary>平均を捨てて貯め直す（追跡の合計も 0 に戻す）。</summary>
    public void Reset() => _resetRequested = true;

    /// <summary>表示用の明るさの調整を変える（次のフレームで描き直す）。</summary>
    public void SetStretch(double black, double white, double gamma)
    {
        _stretch = (black, Math.Max(white, black + 0.01), Math.Clamp(gamma, 0.1, 5));
        _restretchRequested = true;
    }

    /// <summary>直近の平均画像の写し（CV_32FC1、0〜255、今の画面の位置）。無ければ null。呼んだ側が Dispose する。</summary>
    /// <summary>
    /// 最新の平均画像と、それを出したときの画面の動きの合計（<see cref="TrackState.TotalX"/> と同じ向き）。
    /// 後で <c>今の合計 − この値</c> を足すと、この画像の座標が今の画面の座標になる。
    /// </summary>
    public Mat? GetLatestAverage(out int frameCount, out double seconds, out double totalX, out double totalY)
    {
        lock (_latestLock)
        {
            frameCount = _latestCount;
            seconds = _latestSeconds;
            totalX = _latestTotX;
            totalY = _latestTotY;
            return _latestAverage?.Clone();
        }
    }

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
                    _tracker.Clear();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            ClearAll();
            while (_pool.Count > 0) _pool.Pop().Dispose();
            _tracker.Dispose();
        }
    }

    private void Process(GrayFrame frame)
    {
        using var src = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC1, frame.Data);

        if (_resetRequested || frame.Width != _width || frame.Height != _height)
        {
            _resetRequested = false;
            _width = frame.Width;
            _height = frame.Height;
            _baseX = _baseY = 0;
            _resetCount = 0;
            _starActive = false;
            Restart(src, frame.Timestamp, countAsReset: false);
        }
        else
        {
            UpdateTracking(src, frame.Timestamp);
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

        // 基準の位置へずらしてから足す
        if (_alignEnabled && (Math.Abs(_offX) > 0.05 || Math.Abs(_offY) > 0.05))
        {
            using var aligned = new Mat();
            using var m = Shift(-_offX, -_offY);
            Cv2.WarpAffine(src, aligned, m, src.Size(), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
            Cv2.Add(_current.Sum, aligned, _current.Sum, null, MatType.CV_16UC1.Value);
        }
        else
        {
            Cv2.Add(_current.Sum, src, _current.Sum, null, MatType.CV_16UC1.Value);
        }
        _current.Count++;

        if (!emitted && _restretchRequested && _totalCount > 0)
            Emit();

        UpdateStar(src);
    }

    private double TotX => _baseX + _offX;
    private double TotY => _baseY + _offY;

    /// <summary>星の選択の要求を処理し、選んだ星の今の位置を画面の動きから求める。</summary>
    private void UpdateStar(Mat frame)
    {
        (double X, double Y, bool Snap)? request;
        bool clear;
        lock (_starLock)
        {
            request = _starRequest;
            clear = _starClearRequest;
            _starRequest = null;
            _starClearRequest = false;
        }

        if (clear)
        {
            _starActive = false;
            _starNotFound = false;
        }

        if (request is { Snap: false } p)
        {
            _starActive = true;
            _starSnap = false;
            _starNotFound = false;
            _starAnchorX = p.X;
            _starAnchorY = p.Y;
            _starAnchorTotX = TotX;
            _starAnchorTotY = TotY;
            _starSnr = 0;
            _starMisses = 0;
        }
        else if (request is { } r)
        {
            // ノイズの少ない平均画像で探す（無ければこのフレーム）。平均画像は出したときの位置なので、その後の動きを戻す。
            StarSpot? spot = null;
            using (var avg = GetLatestAverage(out _, out _))
            {
                if (avg != null)
                {
                    double ax = r.X - (TotX - _emitTotX), ay = r.Y - (TotY - _emitTotY);
                    if (StarCentroid.Find(avg, ax, ay, StarSearchRadius) is { } s)
                        spot = s with { X = s.X + (TotX - _emitTotX), Y = s.Y + (TotY - _emitTotY) };
                }
            }
            spot ??= StarCentroid.Find(frame, r.X, r.Y, StarSearchRadius);

            if (spot is { } found)
            {
                _starActive = true;
                _starSnap = true;
                _starNotFound = false;
                _starAnchorX = found.X;
                _starAnchorY = found.Y;
                _starAnchorTotX = TotX;
                _starAnchorTotY = TotY;
                _starSnr = found.Snr;
                _starMisses = 0;
            }
            else
            {
                _starActive = false;
                _starNotFound = true;
            }
        }

        PublishStar();
    }

    /// <summary>平均画像ができたときに、選んだ星の重心を取り直す（画面の動きの予測のずれを直す）。</summary>
    private void RefineStar(Mat avgCurrent)
    {
        if (!_starActive || !_starSnap) return;
        double px = _starAnchorX + (TotX - _starAnchorTotX);
        double py = _starAnchorY + (TotY - _starAnchorTotY);
        if (StarCentroid.Find(avgCurrent, px, py, StarRefineRadius, 4) is { } s)
        {
            _starAnchorX = s.X;
            _starAnchorY = s.Y;
            _starAnchorTotX = TotX;
            _starAnchorTotY = TotY;
            _starSnr = s.Snr;
            _starMisses = 0;
        }
        else
        {
            _starMisses++;
        }
    }

    private void PublishStar()
    {
        if (!_starActive)
        {
            _starState = new StarState { Active = false, NotFound = _starNotFound };
            return;
        }
        _starState = new StarState
        {
            Active = true,
            X = _starAnchorX + (TotX - _starAnchorTotX),
            Y = _starAnchorY + (TotY - _starAnchorTotY),
            Confirmed = !_starSnap || _starMisses < 4,
            Snapped = _starSnap,
            Snr = _starSnr,
        };
    }

    /// <summary>このフレームのずれを求め、必要なら平均を貯め直す。</summary>
    private void UpdateTracking(Mat src, long timestamp)
    {
        long t0 = Stopwatch.GetTimestamp();
        var r = _tracker.Track(src);
        double trackMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

        double step = 0;
        bool restart = false;
        if (r.Reliable)
        {
            _unreliable = 0;
            step = Math.Sqrt((r.Dx - _offX) * (r.Dx - _offX) + (r.Dy - _offY) * (r.Dy - _offY));
            _offX = r.Dx;
            _offY = r.Dy;
            if (step > MaxStepPixels) restart = true;
        }
        else
        {
            _unreliable++;
            if (_unreliable >= MaxUnreliableFrames) restart = true;
        }

        if (Math.Sqrt(_offX * _offX + _offY * _offY) > _width * MaxOffsetRatio) restart = true;

        _speed = _speed * 0.7 + step * 0.3;

        if (restart)
        {
            // 今の画面を新しい基準にする（それまでの動きは合計に足しておく）
            _baseX += _offX;
            _baseY += _offY;
            Restart(src, timestamp, countAsReset: true);
        }

        PublishTrack(r.Response, r.Reliable, trackMs, timestamp);
    }

    /// <summary>平均を捨て、今のフレームを基準にして貯め直す。</summary>
    private void Restart(Mat src, long timestamp, bool countAsReset)
    {
        ClearAll();
        _total = new Mat(_height, _width, MatType.CV_32SC1, Scalar.All(0));
        _tracker.SetReference(src);
        _offX = _offY = 0;
        _unreliable = 0;
        _lastResetTimestamp = timestamp;
        if (countAsReset) _resetCount++;
        PublishTrack(1, true, 0, timestamp);
    }

    private void PublishTrack(double response, bool reliable, double trackMs, long timestamp)
    {
        double sinceReset = (timestamp - _lastResetTimestamp) / (double)Stopwatch.Frequency;
        _trackState = new TrackState
        {
            OffsetX = _offX,
            OffsetY = _offY,
            TotalX = _baseX + _offX,
            TotalY = _baseY + _offY,
            Response = response,
            Reliable = reliable,
            Speed = _speed,
            Moving = _speed > 2.0 || (_resetCount > 0 && sinceReset < 1.0),
            ResetCount = _resetCount,
            TrackMs = trackMs,
        };
    }

    private static Mat Shift(double dx, double dy)
    {
        var m = new Mat(2, 3, MatType.CV_64FC1);
        m.Set(0, 0, 1.0); m.Set(0, 1, 0.0); m.Set(0, 2, dx);
        m.Set(1, 0, 0.0); m.Set(1, 1, 1.0); m.Set(1, 2, dy);
        return m;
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

        // 基準の位置の平均
        using var avgRef = new Mat();
        _total.ConvertTo(avgRef, MatType.CV_32FC1, 1.0 / _totalCount);
        double seconds = _closed.Count * BucketSeconds;

        // 追跡の基準を、ノイズの少ない平均画像に更新する（相関が安定する）
        if (_totalCount >= 5) _tracker.SetReference(avgRef);

        // 今の画面の位置へずらす（表示を生の映像と重ねるため）
        var avg = new Mat();
        if (_alignEnabled && (Math.Abs(_offX) > 0.05 || Math.Abs(_offY) > 0.05))
        {
            using var m = Shift(_offX, _offY);
            Cv2.WarpAffine(avgRef, avg, m, avgRef.Size(), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
        }
        else
        {
            avgRef.CopyTo(avg);
        }

        _emitTotX = TotX;
        _emitTotY = TotY;
        RefineStar(avg);

        byte[] display = StretchToBytes(avg, _stretch);

        Mat? old;
        lock (_latestLock)
        {
            old = _latestAverage;
            _latestAverage = avg;
            _latestCount = _totalCount;
            _latestSeconds = seconds;
            _latestTotX = TotX;
            _latestTotY = TotY;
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
        while (_pool.Count > 0)
        {
            var m = _pool.Pop();
            if (m.Width != _width || m.Height != _height) { m.Dispose(); continue; }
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
