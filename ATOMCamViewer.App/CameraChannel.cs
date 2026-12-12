using System.Windows.Media;
using System.Windows.Media.Imaging;
using ATOMCamFinder.Core.Video;
using OpenCvSharp;

namespace ATOMCamViewer.App;

/// <summary>
/// 1 台のカメラの受信・平均・表示の調整をまとめたもの。
/// 受信スレッドで平均と明るさの変換までして、UI は <see cref="Render"/> で最新の 1 枚を取り出す。
/// </summary>
internal sealed class CameraChannel : IDisposable
{
    private readonly DisplayStretch _stretch = new();
    private readonly FrameAverager _averager = new();
    private readonly object _averagerLock = new();
    private readonly FrameSlot _slot = new();
    private RtspGraySource? _source;
    private Task _stopping = Task.CompletedTask;
    private WriteableBitmap? _bitmap;
    private volatile GrayFrame? _lastRaw;
    private volatile bool _showStack;
    private volatile bool _clearRequested;
    private volatile bool _visible;

    private long _rxCount, _shownCount;
    private long _lastStatsTicks = Environment.TickCount64;
    private long _lastRx, _lastShown;

    public CameraChannel(CameraConfig config)
    {
        Config = config;
        ApplyView();
    }

    public CameraConfig Config { get; }

    /// <summary>表示されているタイルにあるか（見えていないときは平均・変換を省く）。</summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            if (!value) _averager.Reset();
        }
    }

    public bool IsConnected => _source != null;
    public string Status { get; private set; } = "未接続";
    public double ReceiveFps { get; private set; }
    public double ShowFps { get; private set; }
    public int Width => _source?.Width ?? 0;
    public int Height => _source?.Height ?? 0;
    public bool UsesFfmpeg => _source?.UsesFfmpeg ?? false;
    public bool IsColor => _lastRaw?.Channels == 3;
    public (int Frames, double Seconds)? LastStack { get; private set; }

    /// <summary>今の設定でつなぐ（つながっていれば、閉じ終えてからつなぎ直す）。</summary>
    public async void Restart(string? ffmpegPath)
    {
        await StopAsync();
        if (!Config.Enabled || Config.Url.Trim().Length == 0)
        {
            Status = Config.Enabled ? "URL が未設定" : "無効";
            return;
        }

        string? ffmpeg = Config.UseFfmpeg ? FfmpegLocator.Locate(ffmpegPath) : null;
        if (Config.UseFfmpeg && ffmpeg == null)
            RtspGraySource.Log($"[{Config.Name}] ffmpeg.exe が見つからないので、内蔵の方式（OpenCV）で受信します");

        _averager.Reset();
        // フレームは受け取ったその場で表示用に写すので、配列は少しだけ使い回せば足りる
        var src = new RtspGraySource(Config.Url.Trim(), Config.UseTcp, Config.LowLatency, ffmpeg, Config.Color)
        {
            BufferPoolSize = 4,
            LogName = Config.Name,
            Decode = MakeDecodeOptions(Config.ReceiveHeight),
        };
        src.FrameReceived += OnFrameReceived;
        src.StatusChanged += (_, msg) => Status = msg;
        _source = src;
        src.Start();
    }

    /// <summary>受信の大きさから、ffmpeg のデコードの設定を作る（16:9 で縮小）。</summary>
    private static FfmpegDecodeOptions MakeDecodeOptions(int receiveHeight)
    {
        int h = receiveHeight is > 0 and < 1080 ? receiveHeight : 0;
        return new FfmpegDecodeOptions
        {
            Width = h > 0 ? h * 16 / 9 : 0,
            Height = h,
            // 何台も受けるので 1 スレッドでデコードする（ffmpeg に任せると、スレッドの切り替えの無駄で CPU を倍以上使う）
            Threads = 1,
        };
    }

    /// <summary>切断する（前の接続を閉じ終えるまで待つ。ATOM Cam は前の接続が残っていると断ることがある）。</summary>
    public Task StopAsync()
    {
        var src = _source;
        _source = null;
        if (src != null)
        {
            src.FrameReceived -= OnFrameReceived;
            Status = "切断中…";
            _stopping = Task.Run(async () =>
            {
                try { await src.StopAsync(); } catch { }
                src.Dispose();
            });
        }
        return _stopping.ContinueWith(t =>
        {
            if (_source == null)
            {
                Status = "未接続";
                _averager.Reset();
                _slot.TryTake(out _, out _, out _, out _);
                _lastRaw = null;
                LastStack = null;
                _clearRequested = true;
            }
        }, TaskScheduler.Default);
    }

    /// <summary>平均・明るさの設定を反映する。</summary>
    public void ApplyView()
    {
        var c = Config;
        if (c.WhiteLevel < c.BlackLevel + 0.1) c.WhiteLevel = Math.Min(255, c.BlackLevel + 0.1);
        _stretch.Set(c.BlackLevel, c.WhiteLevel, c.Gamma);
        _averager.WindowSeconds = Math.Clamp(c.StackSeconds, 0.5, 3);
        if (_showStack != c.ShowStack)
        {
            _showStack = c.ShowStack;
            _averager.Reset();
        }
    }

    /// <summary>今の映像から黒・白を自動で決める。</summary>
    public bool AutoStretch()
    {
        var raw = _lastRaw;
        if (raw == null) return false;
        // 受信の配列は使い回されるので、先に写してから調べる
        using var src = Mat.FromPixelData(raw.Height, raw.Width, MatType.CV_8UC(raw.Channels), raw.Data).Clone();
        using var gray = new Mat();
        if (raw.Channels == 3) Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        else src.CopyTo(gray);
        var (black, white) = ATOMCamFinder.Core.Processing.AutoStretch.Compute(gray);
        Config.BlackLevel = Math.Round(black, 1);
        Config.WhiteLevel = Math.Round(white, 1);
        ApplyView();
        return true;
    }

    // 受信スレッド
    private void OnFrameReceived(object? sender, GrayFrame f)
    {
        _lastRaw = f;
        Interlocked.Increment(ref _rxCount);
        if (!_visible) return;
        _slot.Publish(f.Width, f.Height, f.Channels, buf =>
        {
            if (_showStack)
            {
                lock (_averagerLock) _averager.Add(f, buf);
                LastStack = (_averager.FrameCount, _averager.Seconds);
                _stretch.Apply(buf, buf);
            }
            else
            {
                _stretch.Apply(f.Data, buf);
            }
        });
    }

    /// <summary>UI スレッドから。新しい画像があれば描き直し、表示する画像を返す。</summary>
    public ImageSource? Render()
    {
        if (_clearRequested)
        {
            _clearRequested = false;
            _bitmap = null;
        }
        if (_slot.TryTake(out var data, out int w, out int h, out int ch))
        {
            var fmt = ch == 3 ? PixelFormats.Bgr24 : PixelFormats.Gray8;
            if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h || _bitmap.Format != fmt)
                _bitmap = new WriteableBitmap(w, h, 96, 96, fmt, null);
            _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), data, w * ch, 0);
            _shownCount++;
        }
        return _bitmap;
    }

    /// <summary>1 秒ごとに速度を求め直す（UI スレッドから）。</summary>
    public void UpdateStats()
    {
        long now = Environment.TickCount64;
        double sec = (now - _lastStatsTicks) / 1000.0;
        if (sec < 1) return;
        long rx = Interlocked.Read(ref _rxCount);
        ReceiveFps = (rx - _lastRx) / sec;
        ShowFps = (_shownCount - _lastShown) / sec;
        _lastRx = rx;
        _lastShown = _shownCount;
        _lastStatsTicks = now;
        if (!_showStack) LastStack = null;
    }

    public void Dispose()
    {
        var src = _source;
        _source = null;
        if (src != null)
        {
            src.FrameReceived -= OnFrameReceived;
            src.Dispose();
        }
        lock (_averagerLock) _averager.Dispose();
    }
}
