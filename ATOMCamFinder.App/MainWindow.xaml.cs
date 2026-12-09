using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ATOMCamFinder.Core.Video;

namespace ATOMCamFinder.App;

/// <summary>
/// メイン画面。プレビューの応答を最優先にする:
/// 受信スレッドは「表示用の明るさの調整」までを行い、出来た画像を受け渡し用の枠に置くだけ。
/// UI は描画のタイミング（CompositionTarget.Rendering）で最新の 1 枚だけを取り出して表示する。
/// 表示が追いつかないときは古いフレームを捨てるので、遅れは溜まらない。
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DisplayStretch _stretch = new();
    private RtspGraySource? _source;

    // 3 枚の受け渡し（受信スレッドが書く _back、受け渡し待ちの _ready、UI が読む _front）。
    private readonly object _swapLock = new();
    private byte[] _back = [];
    private byte[] _ready = [];
    private byte[] _front = [];
    private int _readyWidth, _readyHeight;
    private long _readySeq, _shownSeq;

    private WriteableBitmap? _bitmap;
    private bool _loading = true;

    // 統計
    private int _rxCount, _shownCount;
    private readonly Stopwatch _statsWatch = Stopwatch.StartNew();
    private string _status = "未接続";

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);

        UrlBox.Text = _settings.RtspUrl;
        TcpCheck.IsChecked = _settings.UseTcp;
        AutoConnectCheck.IsChecked = _settings.AutoConnect;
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
        Title = $"ATOMCamFinder {VersionText.Text}";

        _loading = false;
        ApplyStretch();
        ApplyFlip();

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
        _settings.Save();

        _source = new RtspGraySource(url, _settings.UseTcp);
        _source.FrameReceived += OnFrameReceived;
        _source.StatusChanged += (_, msg) => _status = msg;
        _source.Start();

        ConnectButton.Content = "切断";
        UrlBox.IsEnabled = false;
        TcpCheck.IsEnabled = false;
    }

    private void Disconnect()
    {
        var src = _source;
        _source = null;
        if (src != null)
        {
            src.FrameReceived -= OnFrameReceived;
            src.Dispose();
        }
        _status = "未接続";
        ConnectButton.Content = "接続";
        UrlBox.IsEnabled = true;
        TcpCheck.IsEnabled = true;
    }

    // ---- 受信スレッド ----

    private void OnFrameReceived(object? sender, GrayFrame frame)
    {
        int n = frame.Width * frame.Height;
        if (_back.Length != n) _back = new byte[n];
        _stretch.Apply(frame.Data, _back);

        lock (_swapLock)
        {
            (_back, _ready) = (_ready, _back);
            _readyWidth = frame.Width;
            _readyHeight = frame.Height;
            _readySeq = frame.Sequence;
        }

        Interlocked.Increment(ref _rxCount);
    }

    // ---- UI（描画のタイミング） ----

    private void OnRendering(object? sender, EventArgs e)
    {
        int w, h;
        long seq;
        lock (_swapLock)
        {
            if (_readySeq == _shownSeq) { UpdateStats(); return; }
            (_front, _ready) = (_ready, _front);
            w = _readyWidth;
            h = _readyHeight;
            seq = _readySeq;
        }
        _shownSeq = seq;

        if (_front.Length < w * h) { UpdateStats(); return; }

        if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
        {
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Gray8, null);
            PreviewImage.Source = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, w, h), _front, w, 0);
        _shownCount++;
        UpdateStats();
    }

    private void UpdateStats()
    {
        double sec = _statsWatch.Elapsed.TotalSeconds;
        if (sec < 1.0) return;

        int rx = Interlocked.Exchange(ref _rxCount, 0);
        int shown = _shownCount;
        _shownCount = 0;
        _statsWatch.Restart();

        string luma = _source?.LumaDirect switch
        {
            true => "輝度を直接受信",
            false => "BGR→Gray 変換",
            _ => "",
        };
        string size = _bitmap != null ? $"{_bitmap.PixelWidth}×{_bitmap.PixelHeight}" : "";
        StatsText.Text = _source == null ? "" : $"{size}  受信 {rx / sec:0.0} fps  表示 {shown / sec:0.0} fps  {luma}";
        StatusText.Text = _status;
    }

    // ---- 表示の調整 ----

    private void Stretch_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyStretch();

    private void ApplyStretch()
    {
        if (_loading) return;
        int black = (int)BlackSlider.Value;
        int white = (int)WhiteSlider.Value;
        if (white <= black)
        {
            white = black + 1;
            WhiteSlider.Value = white;
        }
        _stretch.Set(black, white, GammaSlider.Value);
        _settings.BlackLevel = black;
        _settings.WhiteLevel = white;
        _settings.Gamma = GammaSlider.Value;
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
    }

    // ---- 終了 ----

    private void OnClosing()
    {
        CompositionTarget.Rendering -= OnRendering;
        Disconnect();

        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;
        _settings.UseTcp = TcpCheck.IsChecked == true;
        _settings.RtspUrl = UrlBox.Text.Trim();
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.WindowLeft = b.Left;
        _settings.WindowTop = b.Top;
        _settings.WindowWidth = b.Width;
        _settings.WindowHeight = b.Height;
        _settings.Save();
    }
}
