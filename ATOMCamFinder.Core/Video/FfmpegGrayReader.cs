using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ATOMCamFinder.Core.Video;

/// <summary>
/// 外部の ffmpeg.exe に RTSP を受信させ、輝度（gray、1 画素 1 バイト）の生のフレームを標準出力から読む。
/// OpenCV に同梱の FFmpeg 4.4 は ATOM Cam の RTSP（特に TCP・インターネット越し）を開けないことが多いが、
/// 新しい ffmpeg（5 以降）なら安定して受信できるため。
/// </summary>
internal sealed partial class FfmpegGrayReader : IDisposable
{
    private readonly Process _process;
    private readonly Stream _stdout;
    private readonly Timer _watchdog;
    private readonly int _readTimeoutMs;
    private readonly Queue<string> _lastLines = new();
    private long _lastDataTicks;
    private volatile bool _killed;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public double FrameRate { get; private set; }

    private FfmpegGrayReader(Process process, int readTimeoutMs)
    {
        _process = process;
        _stdout = process.StandardOutput.BaseStream;
        _readTimeoutMs = readTimeoutMs;
        _lastDataTicks = Environment.TickCount64;
        // 読む処理を止めずに打ち切るため、データが来なくなったら ffmpeg を止める（Read が 0 を返して終わる）
        _watchdog = new Timer(_ =>
        {
            if (Environment.TickCount64 - Interlocked.Read(ref _lastDataTicks) > _readTimeoutMs) Kill();
        }, null, 500, 500);
    }

    /// <summary>ffmpeg を起動し、出力の画像の大きさが分かるまで待つ。</summary>
    public static FfmpegGrayReader Open(string exe, string url, bool tcp, bool lowLatency, int openTimeoutMs, int readTimeoutMs, Action<string> log,
        bool color = false, FfmpegDecodeOptions? decode = null)
    {
        decode ??= new FfmpegDecodeOptions();
        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "info" };
        args.AddRange(["-rtsp_transport", tcp ? "tcp" : "udp"]);
        args.AddRange(["-analyzeduration", "2000000", "-probesize", "1000000"]);
        if (lowLatency) args.AddRange(["-fflags", "nobuffer", "-flags", "low_delay"]);
        // 1080p・20 fps 程度なら、GPU（-hwaccel d3d11va）は画像を戻す手間でかえって CPU を使うので使わない
        if (decode.Threads > 0) args.AddRange(["-threads", decode.Threads.ToString()]);
        args.AddRange(["-i", url, "-an", "-sn", "-dn"]);
        // 縮小（面積平均）。ffmpeg の中でするので、送る量と後の計算が減る
        if (decode.Width > 0 && decode.Height > 0) args.AddRange(["-vf", $"scale={decode.Width}:{decode.Height}:flags=area"]);
        args.AddRange(["-f", "rawvideo", "-pix_fmt", color ? "bgr24" : "gray", "pipe:1"]);

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var ready = new ManualResetEventSlim(false);
        int w = 0, h = 0;
        double fps = 0;
        bool inOutput = false;
        var lines = new Queue<string>();

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not { } line) { ready.Set(); return; }
            lock (lines)
            {
                lines.Enqueue(line);
                while (lines.Count > 6) lines.Dequeue();
            }
            if (line.StartsWith("Input #", StringComparison.Ordinal)) inOutput = false;
            if (line.StartsWith("Output #", StringComparison.Ordinal)) inOutput = true;
            if (line.Contains("Video:", StringComparison.Ordinal))
            {
                if (fps <= 0 && FpsPattern().Match(line) is { Success: true } fm
                    && double.TryParse(fm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var f)) fps = f;
                if (inOutput && SizePattern().Match(line) is { Success: true } sm)
                {
                    w = int.Parse(sm.Groups[1].Value);
                    h = int.Parse(sm.Groups[2].Value);
                    ready.Set();
                }
            }
        };
        process.Exited += (_, _) => ready.Set();

        long t0 = Stopwatch.GetTimestamp();
        process.Start();
        process.BeginErrorReadLine();

        bool ok = ready.Wait(openTimeoutMs) && w > 0 && h > 0 && !process.HasExited;
        double sec = (Stopwatch.GetTimestamp() - t0) / (double)Stopwatch.Frequency;
        if (!ok)
        {
            try { process.Kill(true); } catch { }
            process.Dispose();
            string tail;
            lock (lines) tail = string.Join(" / ", lines);
            log($"ffmpeg で開けませんでした（{sec:0.0} 秒）: {tail}");
            throw new InvalidOperationException($"RTSP を開けませんでした（ffmpeg、{sec:0.0} 秒）");
        }

        var reader = new FfmpegGrayReader(process, readTimeoutMs) { Width = w, Height = h, Channels = color ? 3 : 1, FrameRate = fps is > 0 and <= 120 ? fps : 0 };
        log($"ffmpeg で開きました（{sec:0.0} 秒、{w}×{h}、{fps:0.#} fps）");
        return reader;
    }

    /// <summary>1 フレーム読む。切れた・止まったら null。</summary>
    /// <summary>1 画素のバイト数（gray は 1、bgr24 は 3）。</summary>
    public int Channels { get; private init; } = 1;

    public byte[]? ReadFrame(byte[]? reuse = null)
    {
        int size = Width * Height * Channels;
        var buf = reuse != null && reuse.Length == size ? reuse : new byte[size];
        int got = 0;
        while (got < buf.Length)
        {
            int n;
            try { n = _stdout.Read(buf, got, buf.Length - got); }
            catch (Exception) { return null; }
            if (n <= 0) return null;
            got += n;
            Interlocked.Exchange(ref _lastDataTicks, Environment.TickCount64);
        }
        return buf;
    }

    public bool TimedOut => _killed;

    private void Kill()
    {
        if (_killed) return;
        _killed = true;
        try { if (!_process.HasExited) _process.Kill(true); } catch { }
    }

    public void Dispose()
    {
        _watchdog.Dispose();
        Kill();
        try { _process.WaitForExit(3000); } catch { }
        _process.Dispose();
    }

    [GeneratedRegex(@"Video: rawvideo.*?,\s*(\d{2,5})x(\d{2,5})")]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"(\d+(?:\.\d+)?) fps")]
    private static partial Regex FpsPattern();
}

/// <summary>外部の ffmpeg でのデコードの設定（負荷を下げるため）。</summary>
public sealed record FfmpegDecodeOptions
{
    /// <summary>この大きさに縮小して受け取る（0 なら元の大きさ）。</summary>
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>ソフトウェアでデコードするときのスレッド数（0 なら ffmpeg に任せる）。複数のカメラを受けるときは 1 が軽い。</summary>
    public int Threads { get; init; }

    public override string ToString() =>
        (Width > 0 ? $"{Width}×{Height}に縮小" : "原寸") + (Threads > 0 ? $"、{Threads} スレッド" : "");
}

/// <summary>ffmpeg.exe を探す。</summary>
public static class FfmpegLocator
{
    /// <summary>
    /// ffmpeg.exe を探す。指定があればそれ、無ければアプリと同じフォルダ、PATH、winget の場所の順。見つからなければ null。
    /// </summary>
    public static string? Locate(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;

        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe") };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim('"'), "ffmpeg.exe")); } catch { }
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));
        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        // winget のパッケージのフォルダ（Gyan.FFmpeg など）の中
        try
        {
            string pkgs = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(pkgs))
                foreach (var d in Directory.EnumerateDirectories(pkgs, "*FFmpeg*"))
                    foreach (var f in Directory.EnumerateFiles(d, "ffmpeg.exe", SearchOption.AllDirectories))
                        return f;
        }
        catch { }
        return null;
    }
}
