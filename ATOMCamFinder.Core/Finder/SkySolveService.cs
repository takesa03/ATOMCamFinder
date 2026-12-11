using System.Diagnostics;
using ATOMCamFinder.Core.Astrometry;
using ATOMCamFinder.Core.Processing;
using OpenCvSharp;

namespace ATOMCamFinder.Core.Finder;

/// <summary>
/// 1 回の位置の特定の結果。座標は解いた平均画像のもの。
/// 今の画面に重ねるときは <c>今の画面の動きの合計 − TotalX/Y</c> だけずらす。
/// </summary>
public sealed record SkyFix(SkyLocateResult Result, double TotalX, double TotalY, DateTime Time)
{
    public Wcs? Wcs => Result.Solve?.Wcs;

    /// <summary>解いた画像の座標（0 始まり）→ 赤経・赤緯（度）。</summary>
    public (double Ra, double Dec)? ImageToSky(double x, double y)
    {
        if (Wcs is not { } w) return null;
        var (px, py) = w.FromImage(x, y);
        return w.PixelToSky(px, py);
    }

    /// <summary>この位置での画素の大きさ（分角）。広角レンズの歪みがあるので場所で変わる。</summary>
    public double? LocalArcminPerPixel(double x, double y)
    {
        const double d = 8;
        if (ImageToSky(x - d, y) is not { } a || ImageToSky(x + d, y) is not { } b
            || ImageToSky(x, y - d) is not { } c || ImageToSky(x, y + d) is not { } e) return null;
        double h = Separation(a, b) / (2 * d), v = Separation(c, e) / (2 * d);
        return (h + v) / 2 * 60;
    }

    /// <summary>2 点の角距離（度）。</summary>
    public static double Separation((double Ra, double Dec) p, (double Ra, double Dec) q)
    {
        double r = Math.PI / 180;
        double s = Math.Sin(p.Dec * r) * Math.Sin(q.Dec * r) + Math.Cos(p.Dec * r) * Math.Cos(q.Dec * r) * Math.Cos((p.Ra - q.Ra) * r);
        return Math.Acos(Math.Clamp(s, -1, 1)) / r;
    }
}

/// <summary>
/// 一定の間隔で、平均画像を ASTAP で解いて位置を特定する（バックグラウンド）。
/// 望遠鏡を動かしている間は解かない（平均画像が流れているため）。
/// </summary>
public sealed class SkySolveService : IDisposable
{
    private readonly LiveStacker _stacker;
    private readonly SemaphoreSlim _wake = new(0);
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public SkySolveService(LiveStacker stacker) => _stacker = stacker;

    public string AstapPath { get; set; } = AstapSolver.DefaultPath;
    public double IntervalSeconds { get; set; } = 20;

    /// <summary>画角の目安（度、画像の高さ）。ASTAP の探索を絞る。</summary>
    public double FovHeightDegHint { get; set; } = 57;

    /// <summary>下のこの割合は日時やロゴが入るので使わない。</summary>
    public double ExcludeBottomRatio { get; set; } = 0.12;

    public bool IsRunning => _loop != null;
    public bool Busy { get; private set; }

    /// <summary>解けたとき（失敗も含む）。バックグラウンドのスレッドから呼ばれる。</summary>
    public event Action<SkyFix>? Completed;

    /// <summary>状態の文字列。バックグラウンドのスレッドから呼ばれる。</summary>
    public event Action<string>? StatusChanged;

    public void Start()
    {
        if (_loop != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => Loop(token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _loop = null;
        _cts = null;
    }

    /// <summary>待たずに次の解析を始める。</summary>
    public void SolveNow()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    private async Task Loop(CancellationToken token)
    {
        // つないだ直後は平均がたまるまで少し待つ
        try { await _wake.WaitAsync(TimeSpan.FromSeconds(4), token); }
        catch (OperationCanceledException) { return; }

        while (!token.IsCancellationRequested)
        {
            bool attempted = true;
            try
            {
                attempted = await SolveOnce(token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"位置の特定でエラー: {ex.Message}");
            }
            finally
            {
                Busy = false;
            }

            // 平均画像がまだ無くて解かなかったときは、間隔を待たずに少し後でもう一度試す
            double wait = attempted ? Math.Max(3, IntervalSeconds) : 2;
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(wait), token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <returns>解いたか（平均画像が無くて解かなかったときは false）。</returns>
    private async Task<bool> SolveOnce(CancellationToken token)
    {
        // 動かしている間は、止まるまで待つ（最大 30 秒）
        var waited = Stopwatch.StartNew();
        while (_stacker.Track.Moving && waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            StatusChanged?.Invoke("位置の特定: 動きが止まるのを待っています");
            await Task.Delay(500, token);
        }

        using var avg = _stacker.GetLatestAverage(out int count, out _, out double totX, out double totY);
        if (avg == null || count < 5)
        {
            StatusChanged?.Invoke("位置の特定: 平均画像を待っています");
            return false;
        }

        Busy = true;
        StatusChanged?.Invoke("位置の特定: 解析中…");

        using var mask = new Mat(avg.Size(), MatType.CV_8UC1, Scalar.All(0));
        int bottom = (int)(avg.Height * (1 - ExcludeBottomRatio));
        mask.RowRange(bottom, avg.Height).SetTo(Scalar.All(255));

        var options = new SkyLocateOptions
        {
            AstapPath = AstapPath,
            FovHeightDeg = FovHeightDegHint,
            MinStars = 15,
            MaxStars = 40,
            MaxDeepSky = 25,
            UseSip = true,
        };
        var sw = Stopwatch.StartNew();
        var result = await SkyLocator.LocateAsync(avg, mask, options, token);
        sw.Stop();

        Completed?.Invoke(new SkyFix(result, totX, totY, DateTime.Now));
        StatusChanged?.Invoke(result.Success
            ? $"位置の特定: 成功（{sw.Elapsed.TotalSeconds:0.0} 秒、星 {result.StarCount} 個）"
            : $"位置の特定: {result.Message}");
        return true;
    }

    public void Dispose()
    {
        Stop();
        _wake.Dispose();
    }
}
