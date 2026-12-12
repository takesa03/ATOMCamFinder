using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ATOMCamFinder.Core.Video;
using Microsoft.Win32;

namespace ATOMCamViewer.App;

/// <summary>カメラの設定（ふだんは閉じておくポップアップ）。状態もここでだけ見る。</summary>
public partial class SettingsWindow : Window
{
    private readonly MainWindow _main;
    private bool _loading;

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
        RefreshList();
        if (CameraList.Items.Count > 0) CameraList.SelectedIndex = 0;
        UpdateFfmpegText();
        UpdateDetail();
    }

    private CameraChannel? Current => CameraList.SelectedItem as CameraChannelItem is { } i ? i.Channel : null;

    /// <summary>一覧の 1 行（名前の表示のため）。</summary>
    private sealed record CameraChannelItem(CameraChannel Channel)
    {
        public override string ToString() => Channel.Config.ToString();
    }

    private void RefreshList(CameraChannel? select = null)
    {
        select ??= Current;
        _loading = true;
        CameraList.Items.Clear();
        foreach (var ch in _main.Channels) CameraList.Items.Add(new CameraChannelItem(ch));
        _loading = false;
        if (select != null) Select(select);
    }

    internal void Select(CameraChannel ch)
    {
        foreach (CameraChannelItem item in CameraList.Items)
            if (item.Channel == ch) { CameraList.SelectedItem = item; break; }
    }

    private void CameraList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading) UpdateDetail();
    }

    private void UpdateDetail()
    {
        var ch = Current;
        DetailPanel.IsEnabled = ch != null;
        _loading = true;
        var c = ch?.Config ?? new CameraConfig { Name = "" };
        NameBox.Text = c.Name;
        UrlBox.Text = c.Url;
        EnabledCheck.IsChecked = c.Enabled;
        FfmpegCheck.IsChecked = c.UseFfmpeg;
        TcpCheck.IsChecked = c.UseTcp;
        LowLatencyCheck.IsChecked = c.LowLatency;
        ShowStackCheck.IsChecked = c.ShowStack;
        StackSlider.Value = c.StackSeconds;
        ColorCheck.IsChecked = c.Color;
        SizeCombo.SelectedIndex = c.ReceiveHeight switch { >= 1080 => 0, 360 => 2, _ => 1 };
        BlackSlider.Value = c.BlackLevel;
        WhiteSlider.Value = c.WhiteLevel;
        GammaSlider.Value = c.Gamma;
        _loading = false;
        UpdateValueTexts();
        RefreshStatus();
    }

    private void UpdateValueTexts()
    {
        StackValue.Text = $"{StackSlider.Value:0.0} 秒";
        BlackValue.Text = $"{BlackSlider.Value:0.0}";
        WhiteValue.Text = $"{WhiteSlider.Value:0.0}";
        GammaValue.Text = $"{GammaSlider.Value:0.00}";
    }

    // ---- 接続 ----

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || Current is not { } ch) return;
        ch.Config.Name = NameBox.Text;
        _main.RefreshLabels();
        _main.Settings.Save();
        // 一覧の表示を直す（選択はそのまま）
        int i = CameraList.SelectedIndex;
        _loading = true;
        CameraList.Items[i] = new CameraChannelItem(ch);
        CameraList.SelectedIndex = i;
        _loading = false;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } ch) return;
        var c = ch.Config;
        c.Url = UrlBox.Text.Trim();
        c.Enabled = EnabledCheck.IsChecked == true;
        c.UseFfmpeg = FfmpegCheck.IsChecked == true;
        c.UseTcp = TcpCheck.IsChecked == true;
        c.LowLatency = LowLatencyCheck.IsChecked == true;
        c.Color = ColorCheck.IsChecked == true;
        c.ReceiveHeight = SizeCombo.SelectedItem is ComboBoxItem { Tag: string t } ? int.Parse(t) : 540;
        _main.Settings.Save();
        ch.Restart(_main.Settings.FfmpegPath);
        RefreshList(ch);
    }

    private void WebUi_Click(object sender, RoutedEventArgs e)
    {
        if (!CameraWebUi.Open(UrlBox.Text))
            MessageBox.Show(this, "URL からカメラのアドレスが分かりません。", "Web UI", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } ch) await ch.StopAsync();
    }

    // ---- 平均・明るさ（すぐ反映）----

    private void View_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized || Current is not { } ch) return;
        if (WhiteSlider.Value < BlackSlider.Value + 1)
        {
            if (ReferenceEquals(sender, BlackSlider)) WhiteSlider.Value = Math.Min(255, BlackSlider.Value + 1);
            else BlackSlider.Value = Math.Max(0, WhiteSlider.Value - 1);
        }
        var c = ch.Config;
        c.ShowStack = ShowStackCheck.IsChecked == true;
        c.StackSeconds = StackSlider.Value;
        c.BlackLevel = Math.Round(BlackSlider.Value, 1);
        c.WhiteLevel = Math.Round(WhiteSlider.Value, 1);
        c.Gamma = Math.Round(GammaSlider.Value, 2);
        ch.ApplyView();
        UpdateValueTexts();
        SaveSoon();
    }

    private void View_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => View_Changed(sender, (RoutedEventArgs)e);

    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } ch) return;
        if (!ch.AutoStretch())
        {
            StatusText.Text = "映像がまだ無いので、自動で決められません";
            return;
        }
        _main.Settings.Save();
        UpdateDetail();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        BlackSlider.Value = 0;
        WhiteSlider.Value = 255;
        _loading = false;
        GammaSlider.Value = 1.0;
        View_Changed(GammaSlider, new RoutedEventArgs());
    }

    private System.Windows.Threading.DispatcherTimer? _saveTimer;

    /// <summary>スライダーを動かしている間は書き込まず、止まってから保存する。</summary>
    private void SaveSoon()
    {
        _saveTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1),
            System.Windows.Threading.DispatcherPriority.Background, (s, _) =>
            {
                ((System.Windows.Threading.DispatcherTimer)s!).Stop();
                _main.Settings.Save();
            }, Dispatcher);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ---- 一覧の操作 ----

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var ch = _main.AddCamera();
        RefreshList(ch);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } ch) return;
        if (MessageBox.Show(this, $"「{ch.Config.Name}」を一覧から削除しますか？", "カメラの削除",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        int i = CameraList.SelectedIndex;
        _main.RemoveCamera(ch);
        RefreshList();
        if (CameraList.Items.Count > 0) CameraList.SelectedIndex = Math.Min(i, CameraList.Items.Count - 1);
        UpdateDetail();
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (Current is not { } ch) return;
        _main.MoveCamera(ch, delta);
        RefreshList(ch);
    }

    // ---- 状態（1 秒ごと）----

    internal void RefreshStatus()
    {
        if (Current is not { } ch)
        {
            StatusText.Text = "";
            StatsText.Text = "";
            return;
        }
        StatusText.Text = ch.Status;
        if (!ch.IsConnected)
        {
            StatsText.Text = "";
            return;
        }
        string size = ch.Width > 0 ? $"{ch.Width}×{ch.Height}" : "—";
        string how = (ch.UsesFfmpeg ? "ffmpeg で受信" : "内蔵の方式で受信") + (ch.IsColor ? "（カラー）" : "（白黒）");
        string stack = ch.LastStack is { } s ? $"　平均 {s.Frames} 枚 / {s.Seconds:0.0} 秒" : "";
        StatsText.Text = $"{size}　受信 {ch.ReceiveFps:0.0} fps　表示 {ch.ShowFps:0.0} fps　{how}{stack}" +
                         (ch.Visible ? "" : "　（今の画面には出ていない）");
    }

    // ---- 全体 ----

    private void UpdateFfmpegText()
    {
        string? found = FfmpegLocator.Locate(_main.Settings.FfmpegPath);
        FfmpegText.Text = found ?? "見つかりません（内蔵の方式で受信）";
    }

    private void FfmpegPath_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "ffmpeg.exe|ffmpeg.exe|実行ファイル (*.exe)|*.exe", Title = "ffmpeg.exe の場所" };
        _main.Settings.FfmpegPath = dlg.ShowDialog(this) == true ? dlg.FileName : "";
        _main.Settings.Save();
        UpdateFfmpegText();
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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
