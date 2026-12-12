# ATOMCamFinder

ATOM Cam2（atomcam_tools の RTSP）を望遠鏡に載せて、広角のファインダーとして使う Windows アプリです。

- ノイズを減らすため、映像を 0.5〜3 秒ぶん加算平均して表示します（バックグラウンド処理で、プレビューは遅れません）
- 望遠鏡を動かしても、画面の動きを追って平均画像がぼけないようにします
- メイン鏡筒（カメラまたはアイピース）の画角枠と中心の十字を、映像に重ねます
- 星を選んでメイン鏡筒の中心に導入し「確定」すると、その位置をメイン鏡筒の中心として覚えます
- ASTAP で一定間隔ごとに位置を特定し、天体名を重ねます
- 天体名を入れると、その天体の位置（画面の外なら方向と角距離）を示します

## 必要なもの

- Windows 10/11（64 ビット）
- ATOM Cam2 と [atomcam_tools](https://github.com/mnakada/atomcam_tools)（RTSP を有効にする）
- [FFmpeg](https://ffmpeg.org/)（5 以降。`winget install Gyan.FFmpeg` で入ります）
  - RTSP の受信に使います。アプリに内蔵の受信（OpenCV に同梱の FFmpeg 4.4）は、ATOM Cam の RTSP を開けないことが多く、インターネット越し（TCP）ではほぼつながりません
  - 見つからないときは、内蔵の受信で動きます
- 位置の特定と天体名を使うとき：[ASTAP](https://www.hnsky.org/astap.htm) と、広角用の星のデータベース **W08**
  （ATOM Cam の画角は高さ方向で約 57° あるため）

## ATOM Cam の設定

- atomcam_tools で RTSP を有効にします。URL は例えば `rtsp://atomcam.local:8554/video0_unicast` です
- 夜はモノクロの暗視モードにします（カラーナイトビジョンは使いません）。モノクロのほうが感度が高く、アプリは輝度だけを受け取ります

## 使い方

1. RTSP URL を入れて「接続」します
   - 「ffmpeg」にチェックを入れると、外部の ffmpeg.exe で受信します（既定でオン）。ffmpeg.exe はアプリのフォルダ、PATH、winget の場所の順に探します。見つからないときは「…」で場所を選びます
   - インターネット越しにつなぐときは「TCP」にチェックを入れ、ルーターでは RTSP のポート（ATOM Cam 側は 8554）を **TCP** で転送します（UDP の転送は不要です）
2. 「鏡筒・カメラ…」で、メイン鏡筒の焦点距離と、カメラのセンサーの大きさ（またはアイピースの焦点距離と見かけ視界）を登録します
3. **中心を合わせる**
   1. 明るい星を画面でクリックします（緑の丸が付き、望遠鏡を動かしても追いかけます）
   2. 望遠鏡を動かして、その星をメインのカメラやアイピースの中心に入れます
   3. 「確定（中心にする）」を押します。必要なら矢印キー（Shift で大きく）で微調整します
4. **導入する**：目的の天体が十字に来るように望遠鏡を動かします
   - 最下段の「位置を特定」をオンにすると、20 秒ごとに ASTAP で解いて天体名を重ねます（動かしている間は待ちます）
   - 「導入」欄に `M42`、`NGC7000`、`Vega` などを入れて Enter を押すと、画面の中なら紫の丸、外なら中心からの矢印で示します

## 表示の調整

- 平均の秒数：長いほどノイズが減りますが、動かしたときに貯め直す時間が延びます
- 移動時に自動オフ：望遠鏡を動かしている間は平均を止めて、最新の映像を表示します（止まると平均に戻ります）
- 黒・白・ガンマ、「自動」：明るさの調整
- 拡大窓：中心のまわりを 2〜8 倍に拡大して表示します
- 左右反転・上下反転：ATOM Cam の取り付け向きに合わせます

## 設定とログ

設定などは exe と同じフォルダに保存します（書き込みのできるフォルダに置いてください）。

- 設定：`settings.json`
- 鏡筒・カメラの一覧：`equipment.json`
- RTSP のログ：`logs\`（「ログ」ボタンで開きます）

以前の版（`%APPDATA%\ATOMCamFinder\`）の設定と機材一覧は、初回の起動時に写して引き継ぎます。

### 2台のカメラを使う（プロファイル）

`--profile 名前` を付けて起動すると、設定・ログ・一時ファイルをその名前で分けます。同じ exe を2つ起動して、別々のカメラを扱えます。機材一覧は共有です。

```powershell
.\ATOMCamFinder.exe --profile cam2
```

- 設定：`settings.cam2.json`、ログ：`logs\cam2\`
- ウィンドウのタイトルに `[cam2]` と表示します
- ショートカットの「リンク先」の末尾に ` --profile cam2` を書き足すと便利です

## ATOMCamViewer（複数のカメラを見るだけのアプリ）

同じリポジトリに、複数の ATOM Cam の映像を並べて見るだけの `ATOMCamViewer.exe` もあります（位置の特定・拡大・反転はありません）。

- 画面割り：1・4・9 画面（キーの 1・4・9 でも切り替え）。ウィンドウは映像の部分が 16:9 になる大きさに保ちます。カメラが多いときは ◀ ▶（←・→）でページを送ります
- タイルをダブルクリックすると、そのカメラを 1 画面にします（もう一度で元に戻ります）
- 右クリックで、そのカメラの設定を開く・つなぎ直す
- 全画面：F11（Esc で戻る）
- 「設定…」はポップアップで、ふだんは閉じておきます。カメラの追加・削除・並べ替え、接続（URL・ffmpeg・TCP・低遅延・カラー・受信の大きさ）、平均（秒数）、明るさ（黒・白・ガンマ・自動）をカメラごとに設定します。受信の状態もここで見られます
- 設定は exe と同じフォルダの `viewer.json`（`--profile 名前` なら `viewer.名前.json`）
- カラーのまま表示します（「カラー」をオフにすると白黒で、少し軽くなります）。平均は固定したカメラ向けで、動くものはぶれます
- 受信の大きさ（設定画面、カメラごと）：既定は 960×540 です。ffmpeg の中で縮小してから受け取るので、1920×1080 より CPU の負荷がずっと軽くなります。1 画面で細かく見たいカメラだけ 1920×1080 にしてください

## ビルド

.NET 8 SDK が必要です。

```powershell
dotnet build ATOMCamFinder.slnx -c Release
```

1 ファイルにまとめる場合：

```powershell
dotnet publish ATOMCamFinder.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
dotnet publish ATOMCamViewer.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## 構成

- `ATOMCamFinder.Core`
  - `Video`：RTSP の受信（外部の ffmpeg.exe、または OpenCvSharp）、接続の診断
  - `Processing`：加算平均、画面の動きの追跡、明るさの自動調整
  - `Finder`：画角の計算、星の重心、位置の特定の定期実行、導入アシスト
  - `Astrometry`：ASTAP での位置の特定、天体カタログ（HDMI_CAPTURE から流用）
- `ATOMCamFinder.App`：WPF の画面
- `ATOMCamViewer.App`：複数のカメラを並べて見る WPF の画面（Core の受信・平均・明るさの調整を使う）

## 注意

- 天体カタログはアプリに同梱せず、インストール済みの ASTAP の `deep_sky.csv` を実行時に読みます
- ATOM Cam のレンズは歪みが大きいため、画面の端では天体名や画素スケールがずれることがあります

## ライセンス

[MIT License](LICENSE)
