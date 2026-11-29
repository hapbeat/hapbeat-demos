# hapbeat-demos

Hapbeat を体験するためのデモを配布するリポジトリ。**ビルド済みデモアプリ**と、**既存の VR ゲームに触覚を後付けする mod** の 2 系統を収録する。

触覚の体験にはHapbeat実機が必要です。Boxingなどのゲーム操作・描画は、デバイス未接続でも確認できます。

## 1. ビルド済みデモアプリ

最新のビルドは [Releases](https://github.com/hapbeat/hapbeat-demos/releases/latest) から取得できる。

| ファイル | 内容 | 対象 |
|---|---|---|
| `hapbeat-handdemo_all.apk` | XR Interaction Toolkit の Hands Interaction Demo に Hapbeat の触覚を追加したもの。掴む・押す・スナップ・こするの各操作に haptics が返る | Meta Quest（ハンドトラッキング対応機） |

インストール手順（adb / SideQuest / ストアのリリースチャンネル）はドキュメントポータルで説明している。

→ **[XRI デモを APK で試す](https://devtools.hapbeat.com/docs/sdk-integration/unity-sdk/xri-handdemo-apk/)**

Hapbeat と Quest を**同じ Wi-Fi** に接続してから起動する。

## 2. 既存ゲーム向け mod / 触覚 Kit

既存の市販ゲームに mod で触覚を後付けするツール群は、
[hapbeat-modkit](https://github.com/hapbeat/hapbeat-modkit) に移動した。
Pistol Whip / Robo Recall / Blade & Sorcery 向け mod、共通送信コア、
触覚 Kit (vr-shooter-kit) はそちらを参照。

## 3. デモのソースコード

各デモのソースは、1 プロジェクト 1 リポジトリで管理している。公開準備が済んだものから順次 public にする。

| デモ | エンジン | リポジトリ |
|---|---|---|
| Boxing（Quest 向け 90 秒スパーリング） | Unity | `hapbeat-demo-boxing-vr`（公開準備中） |
| GloveBall / Volley（Ultimate Glove Ball アリーナ資産を使った 1 人プレイデモ） | Unity | `hapbeat-demo-gloveball`（公開準備中） |
| T-Rex Encounter | Unreal | `hapbeat-demo-trex-encounter`（公開準備中） |
| Safety Mill VR（フライス盤の安全教育） | Unreal | `hapbeat-demo-safety-mill-vr`（公開準備中） |

ライセンス上ソース形式で再配布できない第三者アセット（Unity XR Hands のサンプルモデル、Meta の手モデル等）は、各リポジトリに含めない。代替モデルや入手手順は各リポジトリの README に記載する。

このリポジトリには、デモ共通の [Demo Switch package](unity/packages/com.hapbeat.demo-switch/README.md)、APK を切り替える [Demo Hub](unity/demo-hub/README.md)、補助スクリプト（`tools/`）と、ビルド済みアプリの Releases を置く。

デモ一式の Quest へのインストールは `tools/install-demos.cmd -Group 1` のように行う。Quest に入れる APK は最新のビルドから `quest-apks/`（git 対象外、アプリ名のファイル名で 1 デモ 1 ファイル）に集めてからそこを入れる（`-CollectOnly` で集めるだけ、`-NoCollect` で集めずに入れる）。`-Group` / `-Player` を付けると、その Quest の全デモの触覚の宛先（`hapbeat-device.json`）も同時に書き込む。2 台目は `-Group 2`。

展示運営用の Android リモコン [Demo Remote](android/demo-remote/README.md)（`android/demo-remote`）は、Demo Switch の切替・アプリ操作、Wi-Fi adb での直接起動、Quest 画面のミラー表示を 1 台のスマホ / タブレットで行う。

Quest の画面を PC に映すには `tools/quest-mirror.cmd` をダブルクリックする（同じ LAN 内の Wi-Fi adb + [scrcpy](https://github.com/Genymobile/scrcpy)。インターネット不要、表示のみ・音声なし。接続中の Quest ごとに「Quest 1 / Quest 2」のウィンドウを並べる）。Quest を再起動した直後は USB を挿した状態で `tools/enable-quest-wifi-adb.cmd`（または quest-mirror.cmd）をダブルクリックすると Wi-Fi adb に切り替わり、ケーブルを抜いてよい。

### 本体保存（FIRE）の準備

会場の Wi-Fi が不安定でも単発の触覚が届くよう、Unity の 5 デモ（Boxing・Energy Duel・FPS・Volley・Hand Demo）と Unreal の 2 デモ（Safety Mill・T-Rex）は、単発のクリップを Hapbeat 本体に入れておき、コマンド（PLAY）で鳴らせる。EventMap・ゲームのコードは変えず、Demo Hub の設定で切り替える。

1. Kit を作る: `python tools/device-kits/build-device-kits.py`（numpy、16 kHz でないクリップには scipy も使う）。各デモの repo の `haptics-fire.json`（Kit の名前と、本体に入れるクリップの名前の一覧）から、`device-kits/<kit>/`（git 対象外。`<kit>-manifest.json` と `install-clips/`、16 kHz PCM16）と、各デモの `Assets/Resources/HapbeatFireTable.json`（クリップ名 → event ID の表。Unity SDK が読む。Unreal のデモは `Content/Hapbeat/FireTable/HapbeatFireTable.json` で、キーはクリップの asset 名 `HC_<名前>`、Unreal SDK の `UHapbeatDelivery` が読む）を書く。最後に Kit ごとの event 数・秒数・容量の見積もりを表示する。`--demo fps` で 1 デモだけ、`--check` で書かずに変わるファイルだけを表示する。表が変わったデモは APK を作り直す。
2. Hapbeat へ入れる: `tools/device-kits/install-device-kits.cmd` をダブルクリックする（または `python tools/device-kits/install-device-kits.py`）。LAN の Hapbeat を一覧し、番号で選んだ台（`--all` で受信機すべて、`--ip <アドレス>` で直接指定）へ全 Kit を順に入れ、最後に本体の Kit の一覧と空きを読み、全 event が入ったかを表にする。`--dry-run` は計画の表示だけで、何も送らない。[hapbeat-helper](https://github.com/hapbeat/hapbeat-helper)（`pipx install hapbeat-helper`）が要る。helper の常駐が動いていればそれを経由し、動いていなければ TCP 7701 へ直接送る。
3. Hub で切り替える: Demo Hub の設定「触覚の送り方」を「本体保存（FIRE）」にする（既定はストリーム）。対応しているデモにだけ渡る。

制約:

1. 本体で鳴らすのは、ループせず、再生中に強さ・左右を変えない単発だけ。ループと、再生中に強さ・左右を動かすもの（溜めのうなり、ParameterBinding の付いたものなど）は、FIRE にしてもストリームのまま鳴る。
2. 本体が同時に鳴らせる単発は 2 本まで（ループ 1 本は別）。
3. 本体の音声の領域は追記だけで、Kit を入れ直すたびに使う量が増える。空きが足りないときは送る前に止まるので、`--erase-first`（本体の Kit をすべて消してから入れる。ここで作っていない Kit も消える）で入れ直す。
4. 強さはストリームと同じ決め方（ゲイン 1 で Studio で決めた大きさ、1 を超えるとそれより大きい。上限なし）。同じ entry・同じゲインなら、FIRE でもストリームでも同じ大きさになる。

## 4. 独立 APK の切替

[`com.hapbeat.demo-switch`](unity/packages/com.hapbeat.demo-switch/README.md) は、前面の Unity APK が UDP 7710 の `DISCOVER` に `HERE` を unicast 応答して Quest の IPv4 を自動検出可能にし、logical demo ID を受けて端末内 allowlist に登録した次の APK を起動する共通 package。M5 controller は独立した `hapbeat-demo-switch-controller-firmware` repo で管理し、[Demo Switch controller tool](https://devtools.hapbeat.com/tools/demo-switch-controller/) から書き込みと設定を行う。触覚 UDP 7700 とは独立しており、この controller は触覚・音声を送信しない。

## ライセンス

このリポジトリに含まれる Hapbeat 製のソースコードは **MIT ライセンス**（[LICENSE](LICENSE)）。

ただし **Releases で配布するビルド済みデモアプリは対象外** で、それらに同梱される
サードパーティアセットは各々のライセンスに従う。デモごとの著作権表示は以下のとおり。

### hapbeat-handdemo

Unity 製の **XR Interaction Toolkit** のサンプルアセットを含む。

- XR Interaction Toolkit copyright © Unity Technologies
- ライセンス: [Unity Companion License](http://www.unity3d.com/legal/licenses/Unity_Companion_License)

## 関連

- [Hapbeat devtools portal](https://devtools.hapbeat.com/) — ドキュメント一式
- [hapbeat-unity-sdk](https://github.com/Hapbeat/hapbeat-unity-sdk) — 自分の Unity プロジェクトに触覚を組み込む場合はこちら
