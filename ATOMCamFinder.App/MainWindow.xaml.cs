using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ATOMCamFinder.Core.Processing;
using ATOMCamFinder.Core.Video;
using OpenCvSharp;

namespace ATOMCamFinder.App;

/// <summary>
/// メイン画面。プレビューの応答を最優先にする:
/// - 受信スレッドは「生の表示なら明るさの調整」と「平均処理のキューへ渡す」だけ。
/// - 平均は <see cref="LiveStacker"/> のスレッドで作る（遅れても受信・表示は待たない）。
/// - UI は描画のタイミング（CompositionTarget.Rendering）で、表示中の方の最新の 1 枚だけを取り出す。
/// </summary>
public partial class MainWindow : System.Windows.Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DisplayStretch _stretch = new();
    private readonly LiveStacker _stacker = new();
    private RtspGraySource? _source;

    private readonly FrameSlot _rawSlot = new();
    private readonly FrameSlot _stackSlot = new();
    private volatile bool _showStack;
    private volatile bool _rawWhileMoving;
    private volatile GrayFrame? _lastRaw;

    private WriteableBitmap? _rawBitmap;
    private WriteableBitmap? _stackBitmap;
    private bool _loading = true;

    // 統計
    private int _rxCount, _shownCount, _stackCount;
    private volatile StackOutput? _lastStack;
    private readonly Stopwatch _statsWatch = Stopwatch.StartNew();
    private string _status = "未接続";

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);

        UrlBox.Text = _settings.RtspUrl;
        TcpCheck.IsChecked = _settings.UseTcp;
        FfmpegCheck.IsChecked = _settings.UseFfmpeg;
        LowLatencyCheck.IsChecked = _settings.LowLatency;
        AutoConnectCheck.IsChecked = _settings.AutoConnect;
        StackCheck.IsChecked = _settings.ShowStack;
        StackSecondsSlider.Value = _settings.StackSeconds;
        RawWhileMovingCheck.IsChecked = _settings.RawWhileMoving;
        BlackSlider.Value = _settings.BlackLevel;
        WhiteSlider.Value = _settings.WhiteLevel;
        GammaSlider.Value = _settings.Gamma;
        FlipHCheck.IsChecked = _settings.FlipHorizontal;
        FlipVCheck.IsChecked = _settings.FlipVertical;

        if (!double.IsNaN(_settings.WindowLeft) && !double.IsNaN(_settings.WindowTop))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _settings.WindowLeft;
            Top = _settings.WindowTop;
        }
        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = ver != null ? $"v{ver}" : "";
        Title = ATOMCamFinder.Core.AppPaths.Profile.Length == 0
            ? $"ATOMCamFinder {VersionText.Text}"
            : $"ATOMCamFinder [{ATOMCamFinder.Core.AppPaths.Profile}] {VersionText.Text}";

        _stacker.OutputReady += OnStackOutput;

        InitFinder();
        InitSky();

        _loading = false;
        ApplyStretch();
        ApplyFlip();
        ApplyStackSettings();
        UpdateOverlay();

        CompositionTarget.Rendering += OnRendering;
        Loaded += (_, _) =>
        {
            if (_settings.AutoConnect) Connect();
        };
        Closing += (_, _) => OnClosing();
    }

    // ---- 接続 ----

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_source != null) Disconnect();
        else Connect();
    }

    private void Connect()
    {
        string url = UrlBox.Text.Trim();
        if (url.Length == 0) return;

        _settings.RtspUrl = url;
        _settings.UseTcp = TcpCheck.IsChecked == true;
        _settings.UseFfmpeg = FfmpegCheck.IsChecked == true;
        _settings.LowLatency = LowLatencyCheck.IsChecked == true;
        _settings.UseFfmpeg = FfmpegCheck.IsChecked == true;
        _settings.Save();

        string? ffmpeg = null;
        if (_settings.UseFfmpeg)
        {
            ffmpeg = FfmpegLocator.Locate(_settings.FfmpegPath);
            if (ffmpeg == null) RtspGraySource.Log("ffmpeg.exe が見つからないので、内蔵の方式（OpenCV）で受信します");
        }

        _stacker.Reset();
        _source = new RtspGraySource(url, _settings.UseTcp, _settings.LowLatency, ffmpeg);
        _source.FrameReceived += OnFrameReceived;
        _source.StatusChanged += (_, msg) => _status = msg;
        _source.Start();
        ApplySolveEnabled();

        ConnectButton.Content = "切断";
        UrlBox.IsEnabled = false;
        TcpCheck.IsEnabled = false;
        FfmpegCheck.IsEnabled = false;
        LowLatencyCheck.IsEnabled = false;
    }

    private async void Disconnect()
    {
        var src = _source;
        _source = null;
        if (src == null) return;
        src.FrameReceived -= OnFrameReceived;

        // 前の接続を閉じ終えるまで次の接続を始めない（ATOM Cam は前の接続が残っていると断ることがある）。
        ConnectButton.Content = "切断中…";
        ConnectButton.IsEnabled = false;
        _status = "切断中…";
        try
        {
            await src.StopAsync();
        }
        catch
        {
        }
        src.Dispose();

        StopSky();

        // 切断したら画面を消す（古い映像を今の空と見間違えないように）。
        _stacker.Reset();
        _stacker.ClearStar();
        _rawSlot.TryTake(out _, out _, out _);
        _stackSlot.TryTake(out _, out _, out _);
        _lastStack = null;
        _lastRaw = null;
        _rawBitmap = null;
        _stackBitmap = null;
        PreviewImage.Source = null;
        ZoomBrush.ImageSource = null;

        _status = "未接続";
        ConnectButton.Content = "接続";
        ConnectButton.IsEnabled = true;
        UrlBox.IsEnabled = true;
        TcpCheck.IsEnabled = true;
        FfmpegCheck.IsEnabled = true;
        LowLatencyCheck.IsEnabled = true;
    }

    private void OpenWebUi_Click(object sender, RoutedEventArgs e)
    {
        if (!CameraWebUi.Open(UrlBox.Text))
            MessageBox.Show(this, "RTSP の URL からカメラのアドレスが分かりません。", "Web UI", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(RtspGraySource.LogDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", RtspGraySource.LogDirectory) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    // ---- 受信スレッド ----

    private void OnFrameReceived(object? sender, GrayFrame frame)
    {
        _lastRaw = frame;
        _stacker.Post(frame);

        // 生の映像は、本画面か拡大窓のどちらかで使うので常に用意する（表の引き当てだけなので軽い）。
        _rawSlot.Publish(frame.Width, frame.Height, dst => _stretch.Apply(frame.Data, dst));

        Interlocked.Increment(ref _rxCount);
    }

    // ---- 平均処理のスレッド ----

    private void OnStackOutput(object? sender, StackOutput output)
    {
        _lastStack = output;
        _stackSlot.Publish(output.Width, output.Height, output.Display);
        Interlocked.Increment(ref _stackCount);
    }

    // ---- UI（描画のタイミング） ----

    /// <summary>平均を表示する設定でも、今は生の映像を出すか（大きく動かしている間）。</summary>
    private bool RawNow => _rawWhileMoving && _stacker.Track.Moving;

    private void OnRendering(object? sender, EventArgs e)
    {
        bool rawChanged = UpdateBitmap(_rawSlot, ref _rawBitmap);
        bool stackChanged = UpdateBitmap(_stackSlot, ref _stackBitmap);

        bool rawNow = RawNow;
        bool mainStack = _showStack && !rawNow && _stackBitmap != null;
        var main = mainStack ? _stackBitmap : _rawBitmap ?? _stackBitmap;
        if (!ReferenceEquals(PreviewImage.Source, main)) PreviewImage.Source = main;
        if (mainStack ? stackChanged : rawChanged) _shownCount++;

        if (main != null && (SceneGrid.Width != main.PixelWidth || SceneGrid.Height != main.PixelHeight))
        {
            SceneGrid.Width = main.PixelWidth;
            SceneGrid.Height = main.PixelHeight;
            UpdateOverlay();
        }

        bool zoomStack = _settings.ZoomUsesStack && !rawNow && _stackBitmap != null;
        var zoom = zoomStack ? _stackBitmap : main;
        if (!ReferenceEquals(ZoomBrush.ImageSource, zoom)) ZoomBrush.ImageSource = zoom;
        UpdateStarMarker();
        UpdateSky();
        UpdateGoto();

        UpdateStats();
    }

    /// <summary>受け渡し口に新しい画像があれば、その画像用のビットマップに書く。</summary>
    private static bool UpdateBitmap(FrameSlot slot, ref WriteableBitmap? bitmap)
    {
        if (!slot.TryTake(out var data, out int w, out int h)) return false;
        if (bitmap == null || bitmap.PixelWidth != w || bitmap.PixelHeight != h)
            bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Gray8, null);
        bitmap.WritePixels(new Int32Rect(0, 0, w, h), data, w, 0);
        return true;
    }

    /// <summary>数字を決まった桁数にそろえる（足りない分は数字と同じ幅の空白 U+2007 で埋める）。</summary>
    private static string Pad(double value, string format, int width)
    {
        string s = value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        return s.Length >= width ? s : new string('\u2007', width - s.Length) + s;
    }

    private void UpdateStats()
    {
        double sec = _statsWatch.Elapsed.TotalSeconds;
        if (sec < 1.0) return;

        int rx = Interlocked.Exchange(ref _rxCount, 0);
        int stacks = Interlocked.Exchange(ref _stackCount, 0);
        int shown = _shownCount;
        _shownCount = 0;
        _statsWatch.Restart();

        StatusText.Text = string.Join("    ", new[] { _status, _starInfo }.Where(t => t.Length > 0));
        SkyText.Text = _skyInfo;
        SkyText.ToolTip = _skyInfo.Length > 0 ? _skyInfo : null;
        if (_source == null)
        {
            StatsText.Text = "";
            StatsText.MinWidth = 0;
            return;
        }

        string luma = _source.UsesFfmpeg ? "ffmpeg で受信" : _source.LumaDirect switch
        {
            true => "輝度を直接受信",
            false => "BGR→Gray 変換",
            _ => "",
        };
        string size = _source.Width > 0 ? $"{_source.Width}×{_source.Height}" : "";
        var st = _lastStack;
        string stack = st != null
            ? $"平均 {Pad(st.Seconds, "0.0", 3)} 秒・{Pad(st.FrameCount, "0", 3)} 枚（{Pad(stacks / sec, "0.0", 4)} 回/秒, {Pad(st.ProcessMs, "0", 3)} ms）"
            : "平均 準備中";
        var tr = _stacker.Track;
        string track = $"移動 {Pad(tr.TotalX, "+0.0;-0.0", 7)},{Pad(tr.TotalY, "+0.0;-0.0", 7)}px（{Pad(tr.Speed, "0.0", 4)}px/枚, 相関 {tr.Response:0.00}, 貯め直し {Pad(tr.ResetCount, "0", 3)}）"
            + (tr.Moving ? " 動作中" : " 　　　");
        StatsText.Text = $"{size}  受信 {Pad(rx / sec, "0.0", 4)} fps  表示 {Pad(shown / sec, "0.0", 4)} fps  {stack}  {track}  {luma}";
        // 文字の幅が変わっても位置が動かないように、幅は広がるだけにする（切断で元に戻す）
        StatsText.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        StatsText.MinWidth = Math.Max(StatsText.MinWidth, StatsText.DesiredSize.Width - StatsText.Margin.Left - StatsText.Margin.Right);
        StatsText.TextAlignment = TextAlignment.Left;
    }

    // ---- 平均 ----

    private void Stack_Changed(object sender, RoutedEventArgs e) => ApplyStackSettings();

    private void StackSeconds_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyStackSettings();

    private void ApplyStackSettings()
    {
        if (_loading) return;
        _settings.ShowStack = StackCheck.IsChecked == true;
        _settings.StackSeconds = StackSecondsSlider.Value;
        _settings.RawWhileMoving = RawWhileMovingCheck.IsChecked == true;
        _showStack = _settings.ShowStack;
        _rawWhileMoving = _settings.RawWhileMoving;
        _stacker.AlignEnabled = true;   // 位置合わせは常にオン（オフにする利点がないため）
        _stacker.WindowSeconds = _settings.StackSeconds;
        // 切り替えた直後も今の画像が出るように
        _stacker.SetStretch(BlackSlider.Value, WhiteSlider.Value, GammaSlider.Value);
    }

    // ---- 表示の調整 ----

    private void Stretch_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyStretch();

    private void ApplyStretch()
    {
        if (_loading) return;
        double black = BlackSlider.Value;
        double white = WhiteSlider.Value;
        if (white <= black + 0.1)
        {
            white = Math.Min(255, black + 0.1);
            _loading = true;
            WhiteSlider.Value = white;
            _loading = false;
        }
        _stretch.Set(black, white, GammaSlider.Value);
        _stacker.SetStretch(black, white, GammaSlider.Value);
        _settings.BlackLevel = black;
        _settings.WhiteLevel = white;
        _settings.Gamma = GammaSlider.Value;
    }

    private void AutoStretch_Click(object sender, RoutedEventArgs e)
    {
        (double Black, double White)? levels = null;
        if (_showStack)
        {
            using var avg = _stacker.GetLatestAverage(out _, out _);
            if (avg != null) levels = AutoStretch.Compute(avg);
        }
        if (levels == null && _lastRaw is { } raw)
        {
            using var m = Mat.FromPixelData(raw.Height, raw.Width, MatType.CV_8UC1, raw.Data);
            levels = AutoStretch.Compute(m);
        }
        if (levels is not { } lv) return;

        _loading = true;
        BlackSlider.Value = lv.Black;
        WhiteSlider.Value = lv.White;
        _loading = false;
        ApplyStretch();
    }

    private void ResetStretch_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        BlackSlider.Value = 0;
        WhiteSlider.Value = 255;
        GammaSlider.Value = 1.0;
        _loading = false;
        ApplyStretch();
    }

    private void Flip_Changed(object sender, RoutedEventArgs e) => ApplyFlip();

    private void ApplyFlip()
    {
        if (_loading) return;
        _settings.FlipHorizontal = FlipHCheck.IsChecked == true;
        _settings.FlipVertical = FlipVCheck.IsChecked == true;
        FlipTransform.ScaleX = _settings.FlipHorizontal ? -1 : 1;
        FlipTransform.ScaleY = _settings.FlipVertical ? -1 : 1;
        ZoomFlipTransform.ScaleX = FlipTransform.ScaleX;
        ZoomFlipTransform.ScaleY = FlipTransform.ScaleY;
        BuildSkyLabels();
    }

    // ---- 終了 ----

    private void OnClosing()
    {
        CompositionTarget.Rendering -= OnRendering;
        // 終了時は閉じ終わるまで待つ（接続を残したまま終わらないように）。
        var src = _source;
        _source = null;
        if (src != null)
        {
            src.FrameReceived -= OnFrameReceived;
            Hide();
            src.Dispose();
        }
        _solver.Dispose();
        _stacker.Dispose();

        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;
        _settings.UseTcp = TcpCheck.IsChecked == true;
        _settings.LowLatency = LowLatencyCheck.IsChecked == true;
        _settings.RtspUrl = UrlBox.Text.Trim();
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        var b = WindowState == WindowState.Normal ? new System.Windows.Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.WindowLeft = b.Left;
        _settings.WindowTop = b.Top;
        _settings.WindowWidth = b.Width;
        _settings.WindowHeight = b.Height;
        _settings.Save();
    }
}
