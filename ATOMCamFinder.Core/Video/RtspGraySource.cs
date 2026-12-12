using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace ATOMCamFinder.Core.Video;

/// <summary>
/// RTSP（ATOM Cam2 の atomcam_tools など）を受信し、グレースケールのフレームとして渡す。
/// </summary>
/// <remarks>
/// - HDMI_CAPTURE の StreamingVideoCapture をもとにしている（切断されたら待って再接続する）。
/// - 暗視モードでもストリームは H.264 の YUV 4:2:0 なので、OpenCV からは BGR で届く。
///   CONVERT_RGB を切って 1 チャンネル（輝度）で届けば変換を省き、届かなければ BGR→Gray に変換する。
///   どちらになったかは <see cref="LumaDirect"/> で分かる。
/// - <see cref="FrameReceived"/> は受信スレッドから呼ばれる。重い処理はそこでしないこと（受信が遅れる）。
/// </remarks>
public sealed class RtspGraySource : IDisposable
{
    // 再接続までの待ち時間。失敗が続くほど延ばす（ATOM Cam 側に前の接続が残っていると、
    // すぐにつなぎ直しても断られるため）。
    // 成功するときは 1〜4 秒で開ける。ATOM Cam は正常に映像を送っていても、FFmpeg（OpenCV 同梱の 4.4）が
    // ときどき開けずに止まるので、長く待たずに諦めてすぐ開き直す方が早くつながる。
    private const int OpenTimeoutMs = 6000;
    private const int ReadTimeoutMs = 5000;

    private static readonly int[] ReconnectDelaysMs = [500, 500, 500, 1000, 1000, 2000, 3000, 5000];

    private readonly string _url;
    private readonly bool _useTcp;
    private readonly bool _lowLatency;
    private readonly bool _color;
    private int _failures;
    private VideoCapture? _capture;
    private FfmpegGrayReader? _ffmpeg;
    private readonly string? _ffmpegPath;
    private CancellationTokenSource? _cts;
    private Task? _task;
    private long _sequence;

    public event EventHandler<GrayFrame>? FrameReceived;

    /// <summary>
    /// 0 より大きければ、フレームの配列をこの枚数だけ使い回す（大きな配列を毎回作らないので、メモリが増えない）。
    /// 受け取った側は、この枚数のフレームが届くまでの間に使い終えること。0 なら毎回新しく作る。
    /// </summary>
    public int BufferPoolSize { get; init; }

    /// <summary>外部の ffmpeg で受けるときのデコードの設定（縮小・GPU）。null なら元の大きさ・ffmpeg に任せる。</summary>
    public FfmpegDecodeOptions? Decode { get; init; }

    private byte[][]? _pool;
    private int _poolIndex;

    /// <summary>使い回しの配列を 1 つ返す（使わない設定なら null）。</summary>
    private byte[]? NextBuffer(int size)
    {
        if (BufferPoolSize <= 0) return null;
        if (_pool == null || _pool.Length != BufferPoolSize) _pool = new byte[BufferPoolSize][];
        _poolIndex = (_poolIndex + 1) % _pool.Length;
        ref var b = ref _pool[_poolIndex];
        if (b == null || b.Length != size) b = new byte[size];
        return b;
    }

    /// <summary>状態の変化（接続・切断・エラー）。受信スレッドから呼ばれる。</summary>
    public event EventHandler<string>? StatusChanged;

    /// <param name="lowLatency">FFmpeg のバッファを減らして遅延を縮める（回線が不安定だとつながりにくくなることがある）。</param>
    /// <param name="ffmpegPath">外部の ffmpeg.exe で受信するときの場所。null なら OpenCV（同梱の FFmpeg 4.4）で受信する。</param>
    /// <param name="color">true ならカラー（BGR、1 画素 3 バイト）のまま届ける。</param>
    public RtspGraySource(string url, bool useTcp, bool lowLatency, string? ffmpegPath = null, bool color = false)
    {
        _color = color;
        _ffmpegPath = ffmpegPath;
        _url = url;
        _useTcp = useTcp;
        _lowLatency = lowLatency;
    }

    /// <summary>ログのフォルダ（exe 横の logs、プロファイル指定時は logs\名前。ファイルは rtsp-日付.log）。</summary>
    public static string LogDirectory => AppPaths.LogDirectory;

    /// <summary>ログの各行の頭に付ける名前（複数のカメラを受けるとき、どのカメラの行か分かるように）。</summary>
    public string? LogName { get; init; }

    /// <summary>このカメラの行としてログに書く。</summary>
    private void LogLine(string message) => Log(string.IsNullOrEmpty(LogName) ? message : $"[{LogName}] {message}");

    public bool IsRunning => _task is { IsCompleted: false };
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double FrameRate { get; private set; }

    /// <summary>輝度を変換なしで受け取れているか（null はまだ分からない）。</summary>
    public bool? LumaDirect { get; private set; }

    /// <summary>外部の ffmpeg.exe で受信しているか。</summary>
    public bool UsesFfmpeg => _ffmpegPath != null;

    /// <summary>ffmpeg で開くまでの上限（インターネット越しも考えて OpenCV より長め）。</summary>
    private const int FfmpegOpenTimeoutMs = 15000;

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _task = Task.Factory.StartNew(() => Run(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// 受信を止める。受信スレッドが接続を閉じ終えたら完了する Task を返す（待たずに戻る）。
    /// ATOM Cam は前の接続が残っていると新しい接続を断ることがあるので、次の接続はこれを待ってから始める。
    /// </summary>
    public Task StopAsync()
    {
        _cts?.Cancel();
        return _task ?? Task.CompletedTask;
    }

    public void Stop()
    {
        var t = StopAsync();
        try { t.Wait(15000); } catch (AggregateException) { }
    }

    private void Connect()
    {
        ReleaseCapture();

        if (_ffmpegPath != null)
        {
            string u = ResolveUrl();
            LogLine($"接続を試みます（ffmpeg: {_ffmpegPath}{(Decode != null ? "、" + Decode : "")}）: {u} ({(_useTcp ? "tcp" : "udp")})");
            try
            {
                _ffmpeg = FfmpegGrayReader.Open(_ffmpegPath, u, _useTcp, _lowLatency, FfmpegOpenTimeoutMs, ReadTimeoutMs, LogLine, _color, Decode);
            }
            catch (InvalidOperationException)
            {
                if (_failures == 4) RtspProbe.LogResponse(u, LogLine);
                throw;
            }
            Width = _ffmpeg.Width;
            Height = _ffmpeg.Height;
            FrameRate = _ffmpeg.FrameRate;
            LumaDirect = true;
            return;
        }

        // FFmpeg の設定（プロセス全体の環境変数として、開くときに OpenCV が読む）。
        // stimeout は応答が無いときに諦めるまでの時間（マイクロ秒）。timeout は FFmpeg 4 では待ち受け（listen）の意味になり、つながらなくなるので使わない。
        string transport = _useTcp ? "tcp" : "udp";
        // analyzeduration / probesize: 開くときにストリームを調べる量を減らして、開くまでの時間を縮める
        // （既定は 5 秒分・5MB まで読むので、1080p では開くのに数秒〜10 秒かかっていた）。
        string options = $"rtsp_transport;{transport}|stimeout;5000000|analyzeduration;2000000|probesize;1000000";
        if (_lowLatency) options += "|fflags;nobuffer|flags;low_delay";
        Environment.SetEnvironmentVariable("OPENCV_FFMPEG_CAPTURE_OPTIONS", options);
        string url = ResolveUrl();
        LogLine($"接続を試みます: {url} ({options})");

        long t0 = Stopwatch.GetTimestamp();
        // 開くまで・1 フレーム読むまでの上限（既定はどちらも 30 秒で、つながらないときに長く待たされる）。
        // 53 = CAP_PROP_OPEN_TIMEOUT_MSEC, 54 = CAP_PROP_READ_TIMEOUT_MSEC
        var cap = new VideoCapture(url, VideoCaptureAPIs.FFMPEG, [53, OpenTimeoutMs, 54, ReadTimeoutMs]);
        double sec = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
        if (!cap.IsOpened())
        {
            cap.Dispose();
            // 調査はサーバーに接続を 1 つ増やし時間もかかるので、5 回続けて失敗したときだけ行う
            if (_failures == 4) RtspProbe.LogResponse(url, LogLine);
            throw new InvalidOperationException($"RTSP を開けませんでした（{sec:0.0} 秒）");
        }
        LogLine($"開きました（{sec:0.0} 秒）");

        cap.Set(VideoCaptureProperties.BufferSize, 1);
        cap.Set(VideoCaptureProperties.ConvertRgb, _color ? 1 : 0);

        Width = (int)cap.Get(VideoCaptureProperties.FrameWidth);
        Height = (int)cap.Get(VideoCaptureProperties.FrameHeight);
        double fps = cap.Get(VideoCaptureProperties.Fps);
        FrameRate = fps is > 0 and <= 120 ? fps : 0;
        _capture = cap;
        LumaDirect = null;
    }

    private void Run(CancellationToken token)
    {
        using var raw = new Mat();
        using var gray = new Mat();

        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_capture == null && _ffmpeg == null)
                {
                    Report(_failures == 0 ? "接続中…" : $"接続中…（{_failures + 1} 回目）");
                    Connect();
                    _gotFrame = false;
                }

                if (_ffmpeg != null)
                {
                    var bytes = _ffmpeg.ReadFrame(NextBuffer(Width * Height * _ffmpeg.Channels));
                    if (bytes == null)
                    {
                        Fail(token, _gotFrame ? (_ffmpeg.TimedOut ? "映像が止まりました" : "切断されました") : "映像が届きません");
                        continue;
                    }
                    if (!_gotFrame)
                    {
                        _gotFrame = true;
                        _failures = 0;
                        Report($"接続しました（{Width}×{Height}、ffmpeg）");
                    }
                    Publish(bytes, Width, Height, _ffmpeg.Channels);
                    continue;
                }

                if (!_capture!.Read(raw) || raw.Empty())
                {
                    Fail(token, _gotFrame ? "切断されました" : "映像が届きません");
                    continue;
                }

                if (!_gotFrame)
                {
                    _gotFrame = true;
                    _failures = 0;
                    Report($"接続しました（{Width}×{Height}）");
                }

                Mat src = _color ? ToBgr(raw, gray) : ToGray(raw, gray);
                int ch = src.Channels();
                int row = src.Width * ch;
                var data = NextBuffer(row * src.Height) ?? new byte[row * src.Height];
                if (src.IsContinuous())
                {
                    Marshal.Copy(src.Data, data, 0, data.Length);
                }
                else
                {
                    for (int y = 0; y < src.Height; y++)
                        Marshal.Copy(src.Ptr(y), data, y * row, row);
                }

                Publish(data, src.Width, src.Height, ch);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Fail(token, ex.Message);
            }
        }

        // 受信スレッドの中で解放する（Read の最中に別スレッドから解放しないため）。
        ReleaseCapture();
        LogLine("受信を終了しました");
    }

    private bool _gotFrame;
    // 名前 → IP の控え（接続をまたいで使い回す）。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ResolvedHosts = new();

    /// <summary>
    /// URL のホスト名（atomcam.local など）を IP アドレスに置き換える。
    /// mDNS（.local）の名前解決は FFmpeg に任せると数秒かかったり失敗したりするので、
    /// ここで一度だけ調べて、つながっている間は使い回す。調べられなければ元の URL のまま。
    /// </summary>
    private string ResolveUrl()
    {
        if (!Uri.TryCreate(_url, UriKind.Absolute, out var uri)) return _url;
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6) return _url;

        // 失敗が続いたら IP が変わったかもしれないので、名前から調べ直す
        if (_failures >= 3 && _failures % 3 == 0) ResolvedHosts.TryRemove(uri.Host, out _);

        ResolvedHosts.TryGetValue(uri.Host, out var resolved);
        if (resolved == null)
        {
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                var task = System.Net.Dns.GetHostAddressesAsync(uri.Host);
                if (task.Wait(5000))
                {
                    var ip = task.Result.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                    if (ip != null)
                    {
                        resolved = ip.ToString();
                        ResolvedHosts[uri.Host] = resolved;
                    }
                }
            }
            catch (Exception ex)
            {
                LogLine($"名前を解決できませんでした: {uri.Host}（{ex.GetBaseException().Message}）");
            }
            double sec = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
            LogLine(resolved != null
                ? $"{uri.Host} → {resolved}（{sec:0.0} 秒）"
                : $"{uri.Host} の IP が分からないので名前のまま接続します（{sec:0.0} 秒）");
        }
        if (resolved == null) return _url;

        var b = new UriBuilder(uri) { Host = resolved };
        return b.Uri.ToString();
    }

    private void Fail(CancellationToken token, string reason)
    {
        ReleaseCapture();
        int delay = ReconnectDelaysMs[Math.Min(_failures, ReconnectDelaysMs.Length - 1)];
        _failures++;
        Report($"{reason}。{delay / 1000.0:0.#} 秒後に再接続します（{_failures} 回目の失敗）");
        Wait(token, delay);
    }

    private void Report(string message)
    {
        LogLine(message);
        StatusChanged?.Invoke(this, message);
    }

    private static readonly object LogLock = new();

    /// <summary>ログファイルに 1 行書く（書けなくても無視する）。</summary>
    public static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(LogDirectory);
                string path = Path.Combine(LogDirectory, $"rtsp-{DateTime.Now:yyyyMMdd}.log");
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }

    /// <summary>受け取ったフレームを BGR の 8bit 3 チャンネルにする。</summary>
    private static Mat ToBgr(Mat raw, Mat bgr)
    {
        if (raw.Type() == MatType.CV_8UC3) return raw;
        if (raw.Channels() == 4) Cv2.CvtColor(raw, bgr, ColorConversionCodes.BGRA2BGR);
        else if (raw.Channels() == 1) Cv2.CvtColor(raw, bgr, ColorConversionCodes.GRAY2BGR);
        else raw.ConvertTo(bgr, MatType.CV_8UC3);
        return bgr;
    }

    /// <summary>受け取ったフレームを 8bit 1 チャンネルにする。</summary>
    private Mat ToGray(Mat raw, Mat gray)
    {
        if (raw.Type() == MatType.CV_8UC1 && raw.Height == Height)
        {
            LumaDirect = true;
            return raw;
        }

        // CONVERT_RGB を切ると、FFmpeg のバックエンドによっては YUV のまま（I420 などで高さが 1.5 倍）届く。
        // その場合は先頭の Height 行が輝度。
        if (raw.Type() == MatType.CV_8UC1 && Height > 0 && raw.Height == Height * 3 / 2)
        {
            LumaDirect = true;
            return raw.RowRange(0, Height);
        }

        LumaDirect = false;
        if (raw.Channels() == 3) Cv2.CvtColor(raw, gray, ColorConversionCodes.BGR2GRAY);
        else if (raw.Channels() == 4) Cv2.CvtColor(raw, gray, ColorConversionCodes.BGRA2GRAY);
        else if (raw.Channels() == 2) Cv2.CvtColor(raw, gray, ColorConversionCodes.YUV2GRAY_YUY2);
        else raw.ConvertTo(gray, MatType.CV_8UC1);
        return gray;
    }

    private void Publish(byte[] data, int width, int height, int channels = 1)
    {
        var frame = new GrayFrame
        {
            Data = data,
            Width = width,
            Height = height,
            Channels = channels,
            Sequence = ++_sequence,
            Timestamp = Stopwatch.GetTimestamp(),
        };
        // 受け取った側の不具合で接続をやり直さないように、ここで分けて捕まえる。
        try { FrameReceived?.Invoke(this, frame); }
        catch (Exception ex) { LogLine($"フレームの処理で例外: {ex}"); }
    }

    private void ReleaseCapture()
    {
        var ff = _ffmpeg;
        _ffmpeg = null;
        if (ff != null)
        {
            long t1 = Stopwatch.GetTimestamp();
            ff.Dispose();
            LogLine($"ffmpeg を止めました（{(Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency:0} ms）");
        }

        var cap = _capture;
        _capture = null;
        if (cap == null) return;
        long t0 = Stopwatch.GetTimestamp();
        cap.Release();
        cap.Dispose();
        LogLine($"接続を閉じました（{(Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency:0} ms）");
    }

    private static void Wait(CancellationToken token, int ms)
    {
        token.WaitHandle.WaitOne(ms);
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
