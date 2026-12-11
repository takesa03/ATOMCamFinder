namespace ATOMCamFinder.Core.Video;

/// <summary>
/// 表示用の明るさの調整（黒レベル・白レベル・ガンマ）を 256 段の表（LUT）で行う。
/// 表は設定を変えたときだけ作り直し、毎フレームは表を引くだけにする。
/// </summary>
public sealed class DisplayStretch
{
    private volatile byte[] _lut = Build(0, 255, 1.0);
    private volatile bool _identity = true;

    public void Set(double black, double white, double gamma)
    {
        var lut = Build(black, white, gamma);
        bool id = true;
        for (int v = 0; v < 256 && id; v++) id = lut[v] == v;
        _lut = lut;
        _identity = id;
    }

    /// <summary><paramref name="src"/> を表で変換して <paramref name="dst"/> に書く（同じ長さ。同じ配列でもよい）。</summary>
    public void Apply(byte[] src, byte[] dst)
    {
        var lut = _lut;
        int n = Math.Min(src.Length, dst.Length);
        if (_identity)
        {
            // 調整なし：写すだけ
            if (!ReferenceEquals(src, dst)) Buffer.BlockCopy(src, 0, dst, 0, n);
            return;
        }
        if (n >= 65536)
        {
            // 大きい画像は OpenCV の表引き（SIMD）で
            using var s = OpenCvSharp.Mat.FromPixelData(1, n, OpenCvSharp.MatType.CV_8UC1, src);
            using var d = OpenCvSharp.Mat.FromPixelData(1, n, OpenCvSharp.MatType.CV_8UC1, dst);
            using var t = OpenCvSharp.Mat.FromPixelData(1, 256, OpenCvSharp.MatType.CV_8UC1, lut);
            OpenCvSharp.Cv2.LUT(s, t, d);
            return;
        }
        for (int i = 0; i < n; i++) dst[i] = lut[src[i]];
    }

    private static byte[] Build(double black, double white, double gamma)
    {
        black = Math.Clamp(black, 0, 254.9);
        white = Math.Clamp(white, black + 0.1, 255);
        gamma = Math.Clamp(gamma, 0.1, 5.0);
        var lut = new byte[256];
        double range = white - black;
        for (int v = 0; v < 256; v++)
        {
            double t = Math.Clamp((v - black) / range, 0, 1);
            lut[v] = (byte)Math.Round(Math.Pow(t, 1.0 / gamma) * 255);
        }
        return lut;
    }
}
