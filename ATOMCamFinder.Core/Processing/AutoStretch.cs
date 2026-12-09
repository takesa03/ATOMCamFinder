using OpenCvSharp;

namespace ATOMCamFinder.Core.Processing;

/// <summary>
/// 空の背景から黒レベル・白レベルを決める（星が見やすくなるように）。
/// 背景の中央値と、ばらつき（MAD × 1.4826）から、黒 = 中央値 − 1σ、白 = 中央値 + k·σ とする。
/// 画素を間引いて数えるので軽い。
/// </summary>
public static class AutoStretch
{
    public static (double Black, double White) Compute(Mat image, double whiteSigma = 25)
    {
        using var f = new Mat();
        image.ConvertTo(f, MatType.CV_32FC1);

        int step = Math.Max(1, (int)Math.Sqrt(f.Width * (double)f.Height / 200_000));
        var samples = new List<float>(f.Width * f.Height / (step * step) + 1);
        var idx = f.GetGenericIndexer<float>();
        for (int y = 0; y < f.Height; y += step)
            for (int x = 0; x < f.Width; x += step)
                samples.Add(idx[y, x]);
        if (samples.Count == 0) return (0, 255);

        samples.Sort();
        double median = samples[samples.Count / 2];
        var dev = samples.Select(v => Math.Abs(v - median)).OrderBy(v => v).ToList();
        double sigma = Math.Max(dev[dev.Count / 2] * 1.4826, 0.2);

        double black = Math.Clamp(median - sigma, 0, 254);
        double white = Math.Clamp(median + whiteSigma * sigma, black + 1, 255);
        return (black, white);
    }
}
