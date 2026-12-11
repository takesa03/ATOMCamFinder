namespace ATOMCamViewer.App;

/// <summary>
/// 別スレッドから UI へ「最新の 1 枚」を渡す受け渡し口（3 枚の使い回し）。
/// 書く側は <see cref="Publish"/>、UI は <see cref="TryTake"/>。取り出されなかった古い画像は上書きされる。
/// </summary>
internal sealed class FrameSlot
{
    private readonly object _lock = new();
    private byte[] _back = [];
    private byte[] _ready = [];
    private byte[] _front = [];
    private int _w, _h, _ch;
    private long _version, _taken;

    /// <summary>書き込み用の配列を受け取り、<paramref name="fill"/> で中身を書いてから公開する。</summary>
    public void Publish(int width, int height, int channels, Action<byte[]> fill)
    {
        int n = width * height * channels;
        if (_back.Length != n) _back = new byte[n];
        fill(_back);
        lock (_lock)
        {
            (_back, _ready) = (_ready, _back);
            _w = width;
            _h = height;
            _ch = channels;
            _version++;
        }
    }

    /// <summary>前回から新しい画像があれば取り出す。返した配列は次の TryTake まで UI が使ってよい。</summary>
    public bool TryTake(out byte[] data, out int width, out int height, out int channels)
    {
        lock (_lock)
        {
            if (_version == _taken || _w == 0 || _ready.Length < _w * _h * _ch)
            {
                data = [];
                width = height = channels = 0;
                return false;
            }
            (_front, _ready) = (_ready, _front);
            _taken = _version;
            data = _front;
            width = _w;
            height = _h;
            channels = _ch;
            return true;
        }
    }
}
