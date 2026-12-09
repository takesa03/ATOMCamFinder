using ATOMCamFinder.Core.Astrometry;

namespace ATOMCamFinder.Core.Finder;

/// <summary>導入したい天体の、今の画面での位置か、画面の外ならその方向。</summary>
public readonly record struct GotoHint(
    bool OnScreen,
    double X, double Y,          // 画面の中なら天体の位置。外なら、中心から天体の方向へ少し進んだ点
    double DirX, double DirY,    // 中心から天体への画面上の向き（長さ 1）
    double DistanceDeg);         // 中心から天体までの角距離

/// <summary>天体名から導入先を探し、位置の特定の結果を使って画面上の位置や方向を求める。</summary>
public static class GotoAssist
{
    /// <summary>名前で探す。「M42」「m 42」「NGC7000」「Vega」など、大文字小文字や空白の違いは無視する。</summary>
    public static IReadOnlyList<SkyObject> Search(DeepSkyCatalog catalog, string query, int max = 8)
    {
        string q = Normalize(query);
        if (q.Length == 0) return [];

        var exact = new List<SkyObject>();
        var prefix = new List<SkyObject>();
        foreach (var o in catalog.Objects)
        {
            bool isExact = false, isPrefix = false;
            foreach (var n in o.Names)
            {
                string nn = Normalize(n);
                if (nn == q) { isExact = true; break; }
                if (nn.StartsWith(q, StringComparison.Ordinal)) isPrefix = true;
            }
            if (isExact) exact.Add(o);
            else if (isPrefix && prefix.Count < max) prefix.Add(o);
        }
        return exact.Concat(prefix.OrderBy(o => o.Names[0].Length)).Take(max).ToList();
    }

    private static string Normalize(string s) =>
        new string(s.Where(c => !char.IsWhiteSpace(c) && c != '_' && c != '-').ToArray()).ToUpperInvariant();

    /// <param name="fix">位置の特定の結果。</param>
    /// <param name="centerX">メイン鏡筒の中心（解いた画像の座標）。</param>
    /// <param name="centerY"></param>
    public static GotoHint? Compute(SkyFix fix, double centerX, double centerY, double raDeg, double decDeg, int width, int height)
    {
        if (fix.ImageToSky(centerX, centerY) is not { } center) return null;
        double dist = SkyFix.Separation(center, (raDeg, decDeg));

        // 画面の中（少し内側）に写っていれば、その位置
        if (fix.Result.SkyToFrame?.Invoke(raDeg, decDeg) is { } p
            && p.X >= 0 && p.Y >= 0 && p.X < width && p.Y < height)
        {
            double dx = p.X - centerX, dy = p.Y - centerY, len = Math.Sqrt(dx * dx + dy * dy);
            return new GotoHint(true, p.X, p.Y, len > 0 ? dx / len : 0, len > 0 ? dy / len : 0, dist);
        }

        // 外なら、中心から天体へ向かう大円の上を少しだけ進んだ点を画面に写して、向きを求める
        double bearing = Bearing(center, (raDeg, decDeg));
        var step = Destination(center, bearing, Math.Min(2, dist));
        if (fix.Result.SkyToFrame?.Invoke(step.Ra, step.Dec) is not { } s) return null;
        double sx = s.X - centerX, sy = s.Y - centerY, sl = Math.Sqrt(sx * sx + sy * sy);
        if (sl < 1e-6) return null;
        return new GotoHint(false, s.X, s.Y, sx / sl, sy / sl, dist);
    }

    /// <summary>p から q への方位角（北から東回り、度）。</summary>
    private static double Bearing((double Ra, double Dec) p, (double Ra, double Dec) q)
    {
        double r = Math.PI / 180;
        double dRa = (q.Ra - p.Ra) * r;
        double y = Math.Sin(dRa) * Math.Cos(q.Dec * r);
        double x = Math.Cos(p.Dec * r) * Math.Sin(q.Dec * r) - Math.Sin(p.Dec * r) * Math.Cos(q.Dec * r) * Math.Cos(dRa);
        return Math.Atan2(y, x) / r;
    }

    /// <summary>p から方位角 bearing の向きに dist 度進んだ点。</summary>
    private static (double Ra, double Dec) Destination((double Ra, double Dec) p, double bearing, double dist)
    {
        double r = Math.PI / 180;
        double d = dist * r, b = bearing * r, dec1 = p.Dec * r;
        double dec2 = Math.Asin(Math.Sin(dec1) * Math.Cos(d) + Math.Cos(dec1) * Math.Sin(d) * Math.Cos(b));
        double ra2 = p.Ra * r + Math.Atan2(Math.Sin(b) * Math.Sin(d) * Math.Cos(dec1), Math.Cos(d) - Math.Sin(dec1) * Math.Sin(dec2));
        return ((ra2 / r % 360 + 360) % 360, dec2 / r);
    }
}
