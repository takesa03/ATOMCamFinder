using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ATOMCamFinder.Core;

namespace ATOMCamViewer.App;

public partial class MainWindow : Window
{
    private readonly ViewerSettings _settings = ViewerSettings.Load();
    private readonly List<CameraChannel> _channels = [];
    private readonly List<Tile> _tiles = [];
    private SettingsWindow? _settingsWindow;

    /// <summary>1 画面に切り替える前の画面割り（ダブルクリックで戻す）。</summary>
    private (int Layout, int Page)? _beforeSingle;

    private bool _fullScreen;
    private WindowState _stateBeforeFull;
    private long _lastStatsTicks;

    private sealed class Tile
    {
        public required Border Root;
        public required Image Image;
        public required TextBlock Label;
        public CameraChannel? Channel;
    }

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
        InitAspect();

        string ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
        Title = AppPaths.Profile.Length == 0 ? $"ATOMCamViewer v{ver}" : $"ATOMCamViewer [{AppPaths.Profile}] v{ver}";

        if (!double.IsNaN(_settings.WindowLeft) && !double.IsNaN(_settings.WindowTop))
        {
            Left = _settings.WindowLeft;
            Top = _settings.WindowTop;
        }
        Width = Math.Max(400, _settings.WindowWidth);
        Height = Math.Max(300, _settings.WindowHeight);
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;

        foreach (var c in _settings.Cameras) _channels.Add(new CameraChannel(c));

        if (_settings.Layout is not (1 or 4 or 9)) _settings.Layout = 4;
        BuildTiles();

        Loaded += (_, _) =>
        {
            foreach (var ch in _channels) ch.Restart(_settings.FfmpegPath);
            if (_channels.Count == 0) OpenSettings(null);
        };
        CompositionTarget.Rendering += OnRendering;
        Closing += OnClosing;
    }

    internal ViewerSettings Settings => _settings;
    internal IReadOnlyList<CameraChannel> Channels => _channels;

    // ---- 画面割り ----

    private static (int Cols, int Rows) GridSize(int layout) => layout switch
    {
        1 => (1, 1),
        9 => (3, 3),
        _ => (2, 2),
    };

    private int PageCount => Math.Max(1, (int)Math.Ceiling(_channels.Count / (double)_settings.Layout));

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) SetLayout(int.Parse(tag));
    }

    private void SetLayout(int layout)
    {
        if (layout == _settings.Layout) return;
        // 今のページの先頭のカメラが見えるページにする
        int first = _settings.Page * _settings.Layout;
        _settings.Layout = layout;
        _settings.Page = first / layout;
        _beforeSingle = null;
        BuildTiles();
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => MovePage(-1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => MovePage(1);

    private void MovePage(int delta)
    {
        int n = PageCount;
        _settings.Page = ((_settings.Page + delta) % n + n) % n;
        BuildTiles();
    }

    /// <summary>画面割りとページに合わせてタイルを並べ直す。</summary>
    internal void BuildTiles()
    {
        if (TileGrid == null) return;
        _settings.Page = Math.Clamp(_settings.Page, 0, PageCount - 1);
        var (cols, rows) = GridSize(_settings.Layout);

        TileGrid.Children.Clear();
        TileGrid.RowDefinitions.Clear();
        TileGrid.ColumnDefinitions.Clear();
        for (int i = 0; i < cols; i++) TileGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < rows; i++) TileGrid.RowDefinitions.Add(new RowDefinition());
        _tiles.Clear();
        foreach (var ch in _channels) ch.Visible = false;

        int start = _settings.Page * _settings.Layout;
        for (int i = 0; i < cols * rows; i++)
        {
            var ch = start + i < _channels.Count ? _channels[start + i] : null;
            var tile = MakeTile(ch);
            Grid.SetColumn(tile.Root, i % cols);
            Grid.SetRow(tile.Root, i / cols);
            TileGrid.Children.Add(tile.Root);
            _tiles.Add(tile);
            if (ch != null) ch.Visible = true;
        }
        PageText.Text = $"{_settings.Page + 1} / {PageCount}";
        HighlightLayoutButton();
    }

    private Tile MakeTile(CameraChannel? ch)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var label = new TextBlock
        {
            Text = ch?.Config.Name ?? "",
            Margin = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xE0, 0xE0, 0xE0)),
            Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)),
            Padding = new Thickness(4, 1, 4, 1),
        };
        var grid = new Grid();
        grid.Children.Add(image);
        grid.Children.Add(label);
        var root = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)),
            BorderThickness = new Thickness(_settings.Layout == 1 ? 0 : 1),
            Background = Brushes.Black,
            Child = grid,
        };
        var tile = new Tile { Root = root, Image = image, Label = label, Channel = ch };

        if (ch != null)
        {
            root.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2) ToggleSingle(ch);
            };
            var menu = new ContextMenu();
            var item = new MenuItem { Header = "このカメラの設定…" };
            item.Click += (_, _) => OpenSettings(ch);
            menu.Items.Add(item);
            var reconnect = new MenuItem { Header = "つなぎ直す" };
            reconnect.Click += (_, _) => ch.Restart(_settings.FfmpegPath);
            menu.Items.Add(reconnect);
            var web = new MenuItem { Header = "Web UI を開く" };
            web.Click += (_, _) => ATOMCamFinder.Core.Video.CameraWebUi.Open(ch.Config.Url);
            menu.Items.Add(web);
            root.ContextMenu = menu;
        }
        return tile;
    }

    /// <summary>ダブルクリック：そのカメラを 1 画面に。1 画面のときは元の画面割りに戻す。</summary>
    private void ToggleSingle(CameraChannel ch)
    {
        if (_settings.Layout == 1 && _beforeSingle is { } back)
        {
            _beforeSingle = null;
            _settings.Layout = back.Layout;
            _settings.Page = back.Page;
        }
        else if (_settings.Layout != 1)
        {
            _beforeSingle = (_settings.Layout, _settings.Page);
            _settings.Layout = 1;
            _settings.Page = _channels.IndexOf(ch);
        }
        else return;
        BuildTiles();
    }

    /// <summary>今の画面割りのボタンを目立たせる。</summary>
    private void HighlightLayoutButton()
    {
        foreach (var b in new[] { Layout1, Layout4, Layout9 })
        {
            bool on = (string)b.Tag == _settings.Layout.ToString();
            if (on) b.Background = (Brush)FindResource("AccentBrush");
            else b.ClearValue(BackgroundProperty);
        }
    }

    // ---- 描画 ----

    private void OnRendering(object? sender, EventArgs e)
    {
        foreach (var t in _tiles)
        {
            if (t.Channel == null) continue;
            var src = t.Channel.Render();
            if (!ReferenceEquals(t.Image.Source, src)) t.Image.Source = src;
        }

        long now = Environment.TickCount64;
        if (now - _lastStatsTicks >= 1000)
        {
            _lastStatsTicks = now;
            foreach (var ch in _channels) ch.UpdateStats();
            _settingsWindow?.RefreshStatus();
        }
    }

    // ---- 設定 ----

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(null);

    private void OpenSettings(CameraChannel? select)
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(this) { Owner = this };
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
        if (select != null) _settingsWindow.Select(select);
    }

    internal CameraChannel AddCamera()
    {
        var c = new CameraConfig { Name = $"カメラ {_channels.Count + 1}", Url = "rtsp://atomcam.local:8554/video0_unicast" };
        _settings.Cameras.Add(c);
        var ch = new CameraChannel(c);
        _channels.Add(ch);
        _settings.Save();
        BuildTiles();
        return ch;
    }

    internal async void RemoveCamera(CameraChannel ch)
    {
        _channels.Remove(ch);
        _settings.Cameras.Remove(ch.Config);
        _settings.Save();
        BuildTiles();
        await ch.StopAsync();
        ch.Dispose();
    }

    internal void MoveCamera(CameraChannel ch, int delta)
    {
        int i = _channels.IndexOf(ch);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _channels.Count) return;
        (_channels[i], _channels[j]) = (_channels[j], _channels[i]);
        (_settings.Cameras[i], _settings.Cameras[j]) = (_settings.Cameras[j], _settings.Cameras[i]);
        _settings.Save();
        BuildTiles();
    }

    /// <summary>名前が変わったときなど、タイルの表示だけ直す。</summary>
    internal void RefreshLabels()
    {
        foreach (var t in _tiles)
            if (t.Channel != null) t.Label.Text = t.Channel.Config.Name;
    }

    // ---- 全画面・キー ----

    private void FullScreen_Click(object sender, RoutedEventArgs e) => SetFullScreen(!_fullScreen);

    private void SetFullScreen(bool on)
    {
        if (on == _fullScreen) return;
        _fullScreen = on;
        if (on)
        {
            _stateBeforeFull = WindowState;
            ToolBar.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal; // いったん戻さないとタスクバーが隠れない
            WindowState = WindowState.Maximized;
        }
        else
        {
            ToolBar.Visibility = Visibility.Visible;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _stateBeforeFull;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F11: SetFullScreen(!_fullScreen); e.Handled = true; break;
            case Key.Escape when _fullScreen: SetFullScreen(false); e.Handled = true; break;
            case Key.Left: MovePage(-1); e.Handled = true; break;
            case Key.Right: MovePage(1); e.Handled = true; break;
            case Key.D1 or Key.NumPad1: SetLayout(1); break;
            case Key.D4 or Key.NumPad4: SetLayout(4); break;
            case Key.D9 or Key.NumPad9: SetLayout(9); break;
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CompositionTarget.Rendering -= OnRendering;
        if (_fullScreen) SetFullScreen(false);
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.WindowLeft = b.Left;
        _settings.WindowTop = b.Top;
        _settings.WindowWidth = b.Width;
        _settings.WindowHeight = b.Height;
        _settings.Save();
        foreach (var ch in _channels) ch.Dispose();
    }
}
