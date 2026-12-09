using OpenCvSharp;

namespace ATOMCamFinder.Core.Finder;

/// <summary>見つけた星（重心の位置と、背景のばらつきに対する明るさの比）。</summary>
public readonly record struct StarSpot(double X, double Y, double Peak, double Snr);

/// <summary>指定した位置の近くで、いちばん明るい星の重心を求める。</summary>
public static class StarCentroid
{
    /// <param name="image">8bit か 32bit 小数の 1 チャンネル画像。</param>
    /// <param name="x">探す中心（画素）。</param>
    /// <param name="y">探す中心（画素）。</param>
    /// <param name="searchRadius">この半径の中でいちばん明るい点を探す。</param>
    /// <param name="minSnr">背景のばらつき（σ）の何倍以上明るければ星とみなすか。</param>
    public static StarSpot? Find(Mat image, double x, double y, int searchRadius, double minSnr = 5)
    {
        int margin = searchRadius + 8;
        int x0 = (int)Math.Round(x) - margin, y0 = (int)Math.Round(y) - margin;
        var rect = new Rect(x0, y0, margin * 2 + 1, margin * 2 + 1)
            .Intersect(new Rect(0, 0, image.Width, image.Height));
        if (rect.Width < 9 || rect.Height < 9) return null;

        using var patch = new Mat();
        new Mat(image, rect).ConvertTo(patch, MatType.CV_32FC1);
        var idx = patch.GetGenericIndexer<float>();

        // 背景（中央値）とばらつき（MAD × 1.4826）は、探す範囲の外側の縁から求める
        var ring = new List<float>();
        double cx = x - rect.X, cy = y - rect.Y;
        for (int j = 0; j < patch.Height; j++)
            for (int i = 0; i < patch.Width; i++)
            {
                double d2 = (i - cx) * (i - cx) + (j - cy) * (j - cy);
                if (d2 > (searchRadius + 3) * (searchRadius + 3)) ring.Add(idx[j, i]);
            }
        if (ring.Count < 20) return null;
        ring.Sort();
        double bg = ring[ring.Count / 2];
        var dev = ring.Select(v => Math.Abs(v - bg)).OrderBy(v => v).ToList();
        double sigma = Math.Max(dev[dev.Count / 2] * 1.4826, 0.5);

        // 探す範囲でいちばん明るい点（3×3 の平均で、1 画素だけのノイズに釣られないようにする）
        double best = double.MinValue;
        int bx = -1, by = -1;
        for (int j = 1; j < patch.Height - 1; j++)
            for (int i = 1; i < patch.Width - 1; i++)
            {
                double d2 = (i - cx) * (i - cx) + (j - cy) * (j - cy);
                if (d2 > searchRadius * searchRadius) continue;
                double s = 0;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                        s += idx[j + dj, i + di];
                if (s > best) { best = s; bx = i; by = j; }
            }
        if (bx < 0) return null;

        double peak = best / 9 - bg;
        double snr = peak / sigma;
        if (snr < minSnr) return null;

        // 明るい点のまわり（半径 4）で、背景を引いた明るさで重み付けした重心
        double sw = 0, sx = 0, sy = 0;
        double floor = bg + 2 * sigma;
        for (int j = Math.Max(0, by - 4); j <= Math.Min(patch.Height - 1, by + 4); j++)
            for (int i = Math.Max(0, bx - 4); i <= Math.Min(patch.Width - 1, bx + 4); i++)
            {
                if ((i - bx) * (i - bx) + (j - by) * (j - by) > 16) continue;
                double w = idx[j, i] - floor;
                if (w <= 0) continue;
                sw += w;
                sx += w * i;
                sy += w * j;
            }
        if (sw <= 0) return new StarSpot(bx + rect.X, by + rect.Y, peak, snr);
        return new StarSpot(sx / sw + rect.X, sy / sw + rect.Y, peak, snr);
    }
}
