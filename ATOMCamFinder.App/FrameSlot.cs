namespace ATOMCamFinder.App;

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
    private int _w, _h;
    private long _version, _taken;

    /// <summary>書き込み用の配列を受け取り、<paramref name="fill"/> で中身を書いてから公開する。</summary>
    public void Publish(int width, int height, Action<byte[]> fill)
    {
        int n = width * height;
        if (_back.Length != n) _back = new byte[n];
        fill(_back);
        lock (_lock)
        {
            (_back, _ready) = (_ready, _back);
            _w = width;
            _h = height;
            _version++;
        }
    }

    /// <summary>出来上がった配列をそのまま公開する（写さない）。</summary>
    public void Publish(int width, int height, byte[] data)
    {
        lock (_lock)
        {
            _ready = data;
            _w = width;
            _h = height;
            _version++;
        }
    }

    /// <summary>前回から新しい画像があれば取り出す。返した配列は次の TryTake まで UI が使ってよい。</summary>
    public bool TryTake(out byte[] data, out int width, out int height)
    {
        lock (_lock)
        {
            if (_version == _taken || _ready.Length < _w * _h || _w == 0)
            {
                data = [];
                width = height = 0;
                return false;
            }
            (_front, _ready) = (_ready, _front);
            _taken = _version;
            data = _front;
            width = _w;
            height = _h;
            return true;
        }
    }
}
