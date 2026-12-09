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
    private const int ReconnectDelayMs = 3000;

    private readonly string _url;
    private readonly bool _useTcp;
    private VideoCapture? _capture;
    private CancellationTokenSource? _cts;
    private Task? _task;
    private long _sequence;

    public event EventHandler<GrayFrame>? FrameReceived;

    /// <summary>状態の変化（接続・切断・エラー）。受信スレッドから呼ばれる。</summary>
    public event EventHandler<string>? StatusChanged;

    public RtspGraySource(string url, bool useTcp)
    {
        _url = url;
        _useTcp = useTcp;
    }

    public bool IsRunning => _task is { IsCompleted: false };
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double FrameRate { get; private set; }

    /// <summary>輝度を変換なしで受け取れているか（null はまだ分からない）。</summary>
    public bool? LumaDirect { get; private set; }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _task = Task.Factory.StartNew(() => Run(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _task?.Wait(5000); } catch (AggregateException) { }
        _task = null;
    }

    private void Connect()
    {
        ReleaseCapture();

        // 遅延を減らすため、FFmpeg のバッファを最小にする（プロセス全体の環境変数として OpenCV が読む）。
        string transport = _useTcp ? "tcp" : "udp";
        Environment.SetEnvironmentVariable("OPENCV_FFMPEG_CAPTURE_OPTIONS",
            $"rtsp_transport;{transport}|fflags;nobuffer|flags;low_delay|max_delay;0");

        var cap = new VideoCapture(_url, VideoCaptureAPIs.FFMPEG);
        if (!cap.IsOpened())
        {
            cap.Dispose();
            throw new InvalidOperationException($"RTSP に接続できませんでした: {_url}");
        }

        cap.Set(VideoCaptureProperties.BufferSize, 1);
        cap.Set(VideoCaptureProperties.ConvertRgb, 0);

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
                if (_capture == null)
                {
                    StatusChanged?.Invoke(this, $"接続中: {_url}");
                    Connect();
                    StatusChanged?.Invoke(this, $"接続しました（{Width}×{Height}）");
                }

                if (!_capture!.Read(raw) || raw.Empty())
                {
                    StatusChanged?.Invoke(this, "切断されました。再接続します…");
                    ReleaseCapture();
                    Wait(token, ReconnectDelayMs);
                    continue;
                }

                Mat src = ToGray(raw, gray);
                var data = new byte[src.Width * src.Height];
                if (src.IsContinuous())
                {
                    Marshal.Copy(src.Data, data, 0, data.Length);
                }
                else
                {
                    for (int y = 0; y < src.Height; y++)
                        Marshal.Copy(src.Ptr(y), data, y * src.Width, src.Width);
                }

                FrameReceived?.Invoke(this, new GrayFrame
                {
                    Data = data,
                    Width = src.Width,
                    Height = src.Height,
                    Sequence = ++_sequence,
                    Timestamp = Stopwatch.GetTimestamp(),
                });
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                StatusChanged?.Invoke(this, $"エラー: {ex.Message}");
                ReleaseCapture();
                Wait(token, ReconnectDelayMs);
            }
        }

        // 受信スレッドの中で解放する（Read の最中に別スレッドから解放しないため）。
        ReleaseCapture();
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

    private void ReleaseCapture()
    {
        var cap = _capture;
        _capture = null;
        cap?.Release();
        cap?.Dispose();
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
