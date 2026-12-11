# ATOMCamFinder のアイコン（白系統）
# 必要なもの: Python 3 と Pillow (pip install pillow)
# SynScanControl のアイコン（角丸の背景・線で描いたモニター・後ろにずらした枠・画面の星）の枠をそのまま使い、
# 画面の中に大きなターゲットマーカー（円と、円を貫くすき間付きの十字）を置く。
import math, os, sys
from PIL import Image, ImageDraw, ImageFilter

S = 4                      # 描画は 1024px (= 256 x 4) で行い、縮小して滑らかにする
N = 256 * S


def sc(v):
    return int(round(v * S))


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


# ---- 色（白系統。背景は黒に近い青みのグレー）----
BG_TOP = (34, 38, 48)       # 背景（上）
BG_BOT = (18, 20, 27)       # 背景（下）
SCREEN = (22, 26, 35)       # 画面の中
LINE = (246, 249, 253)      # モニターの線
LINE_GLOW = (200, 215, 255)
ECHO = (176, 186, 204)      # 後ろの枠
STAR = (255, 255, 255)
FOV = (236, 242, 252)       # 画角枠
CROSS = (255, 255, 255)     # 中心マーカー
TARGET_STAR = (255, 255, 255)


def rounded_mask(size, box, r):
    m = Image.new('L', size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, r, fill=255)
    return m


def make(viewer=False):
    img = Image.new('RGBA', (N, N), (0, 0, 0, 0))

    grad = Image.new('RGBA', (N, N))
    gd = ImageDraw.Draw(grad)
    for y in range(N):
        gd.line([(0, y), (N, y)], fill=lerp(BG_TOP, BG_BOT, y / N) + (255,))
    img.paste(grad, (0, 0), rounded_mask((N, N), (0, 0, N - 1, N - 1), sc(54)))

    mx0, my0, mx1, my1 = 22, 50, 184, 160
    r = 12

    layer = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    for k, a in ((3, 70), (2, 110), (1, 160)):
        dx, dy = 14 * k, 13 * k
        ld.rounded_rectangle((sc(mx0 + dx), sc(my0 + dy), sc(mx1 + dx), sc(my1 + dy)), sc(r), outline=ECHO + (a,), width=sc(3))
    img.alpha_composite(layer)

    scr = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    ImageDraw.Draw(scr).rounded_rectangle((sc(mx0), sc(my0), sc(mx1), sc(my1)), sc(r), fill=SCREEN + (255,))
    img.alpha_composite(scr)

    st = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    sd = ImageDraw.Draw(st)
    stars = [(40, 64, 1.6), (66, 58, 1.2), (156, 66, 1.8), (172, 92, 1.2), (36, 96, 1.0),
             (38, 138, 1.4), (92, 150, 1.2), (140, 152, 1.6), (170, 136, 1.0), (126, 58, 1.0), (60, 150, 1.1)]
    for x, y, rr in stars:
        sd.ellipse((sc(x - rr), sc(y - rr), sc(x + rr), sc(y + rr)), fill=STAR + (200,))
    img.alpha_composite(st)

    # ---- ファインダーの表示（画面の中央）----
    fnd = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    d = ImageDraw.Draw(fnd)
    cx, cy = 103, 105

    if viewer:
        # ATOMCamViewer：画面を 2×2 に分けた枠（複数のカメラを並べて見る）
        x0, y0, x1, y1 = 34, 62, 172, 148
        g = 9
        tw, th = (x1 - x0 - g) / 2, (y1 - y0 - g) / 2
        for i in range(2):
            for j in range(2):
                tx, ty = x0 + i * (tw + g), y0 + j * (th + g)
                d.rounded_rectangle((sc(tx), sc(ty), sc(tx + tw), sc(ty + th)), sc(5), outline=CROSS + (255,), width=sc(5))
        return finish(img, fnd, mx0, my0, mx1, my1, r)

    # 中心のターゲットマーカー（照準：円と、円を貫く十字。真ん中はすき間を空ける）
    rc = 36
    d.ellipse((sc(cx - rc), sc(cy - rc), sc(cx + rc), sc(cy + rc)), outline=CROSS + (255,), width=sc(5.5))
    gap, arm = 11, 45
    w = sc(5.5)
    for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
        d.line([(sc(cx + dx * gap), sc(cy + dy * gap)), (sc(cx + dx * arm), sc(cy + dy * arm))], fill=CROSS + (255,), width=w)

    # 中心に導入した星
    rr = 3.6
    d.ellipse((sc(cx - rr), sc(cy - rr), sc(cx + rr), sc(cy + rr)), fill=TARGET_STAR + (255,))

    return finish(img, fnd, mx0, my0, mx1, my1, r)


def finish(img, fnd, mx0, my0, mx1, my1, r):
    # 光らせる
    glow_src = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    ImageDraw.Draw(glow_src).rounded_rectangle((sc(mx0), sc(my0), sc(mx1), sc(my1)), sc(r), outline=LINE_GLOW + (255,), width=sc(6))
    img.alpha_composite(glow_src.filter(ImageFilter.GaussianBlur(sc(5))))
    img.alpha_composite(fnd.filter(ImageFilter.GaussianBlur(sc(2.5))))
    img.alpha_composite(fnd)

    # モニターの線とスタンド
    ol = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    od = ImageDraw.Draw(ol)
    od.rounded_rectangle((sc(mx0), sc(my0), sc(mx1), sc(my1)), sc(r), outline=LINE + (255,), width=sc(5))
    midx = (mx0 + mx1) / 2
    od.rectangle((sc(midx - 4), sc(my1 + 2), sc(midx + 4), sc(my1 + 18)), fill=LINE + (255,))
    od.rounded_rectangle((sc(midx - 26), sc(my1 + 16), sc(midx + 26), sc(my1 + 22)), sc(3), fill=LINE + (255,))
    img.alpha_composite(ol)

    return img.resize((256, 256), Image.LANCZOS)


if __name__ == '__main__':
    # 使い方: python tools/make_icon.py [--preview]
    #   ATOMCamFinder.App/AppIcon.ico (16〜256 px) を作り直す。--viewer なら ATOMCamViewer.App/AppIcon.ico（2×2 の枠）。--preview で各サイズを並べた見本 (tools/icon_preview.png) も作る
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    viewer = '--viewer' in sys.argv
    icon = make(viewer)
    sizes = [16, 24, 32, 48, 64, 128, 256]
    ico = os.path.join(root, 'ATOMCamViewer.App' if viewer else 'ATOMCamFinder.App', 'AppIcon.ico')
    icon.save(ico, format='ICO', sizes=[(s, s) for s in sizes])
    print('saved', ico)
    if '--preview' in sys.argv:
        prev = [256, 64, 48, 32, 24, 16]
        W = sum(prev) + 20 * (len(prev) + 1)
        sheet = Image.new('RGBA', (W, 2 * (256 + 40)), (255, 255, 255, 255))
        ImageDraw.Draw(sheet).rectangle((0, 256 + 40, W, 2 * (256 + 40)), fill=(32, 32, 32, 255))
        x = 20
        for s in prev:
            im = icon.resize((s, s), Image.LANCZOS)
            for row in (0, 1):
                sheet.alpha_composite(im, (x, row * (256 + 40) + 20 + (256 - s) // 2))
            x += s + 20
        p = os.path.join(root, 'tools', 'icon_preview_viewer.png' if viewer else 'icon_preview.png')
        sheet.save(p)
        print('saved', p)
