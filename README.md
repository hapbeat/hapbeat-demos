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

## 5. 自分のアプリを Demo Hub に対応させる（クイックスタート）

Demo Hub は、Quest に入れた複数の VR アプリを 1 本ずつ順に体験してもらうための仕組み。HMD の中の待機アプリ（[Demo Hub](unity/demo-hub/README.md)）と、スタッフのスマホ・PC のリモコン（[Demo Remote](android/demo-remote/README.md)）の 2 つで動く。Hub は、Quest に入っているアプリのうち「対応の記述」を持つものを自動で見つけるので、自分のアプリを足すのに Hub やリモコンを作り直す必要はない。

Unity のアプリの対応に要るのは、package・設定アセット・記述ファイルの 3 つだけ（C# は任意）。Hapbeat の SDK と実機は、Unity のアプリの対応には要らない。

> 公開の clone からのビルドと、第三者のアプリでの実機の動作は、まだ通しで確かめていない。詰まった点は Issue で知らせてほしい。

### 5.1 用意するもの

- Meta Quest（開発者モードと USB デバッグを有効にする）、Android 8 以上のスマホ、同じ Wi-Fi（端末どうしの通信を止める設定〔AP isolation〕は切る）
- PC: Git と [Git LFS](https://git-lfs.com/)、adb、Unity 6000.0.59f2（Android Build Support）、Android Studio（JDK 17 以上と Android SDK Platform 36）

```powershell
git lfs install
git clone https://github.com/hapbeat/hapbeat-demos.git
```

### 5.2 Hub とリモコンを入れる

ビルド済みの APK はまだ Releases に無いので、各自でビルドする。

**リモコン（スマホ）**: スマホを USB でつなぎ（USB デバッグを許可）、次を実行する。ビルドして、見えているスマホ・タブレットに入れて起動する。

```powershell
cd hapbeat-demos\android\demo-remote
"sdk.dir=$($env:LOCALAPPDATA -replace '\\','/')/Android/Sdk" | Set-Content local.properties
$env:JAVA_HOME='C:\Program Files\Android\Android Studio\jbr'
.\gradlew.bat assembleDebug
adb install -r app\build\outputs\apk\debug\app-debug.apk
```

初回の起動で「隔離 LAN で署名なしを使う」を選ぶ。PC で使う場合は `tools\build-demo-remote-installer.cmd` で Windows 版のインストーラができる（詳しくは [Demo Remote の README](android/demo-remote/README.md)）。

**Hub（Quest）**: ビルドの前に 2 つ直す。

1. `unity/demo-hub/Packages/manifest.json` の `com.hapbeat.sdk` を、公開の SDK に書き換える: `"com.hapbeat.sdk": "https://github.com/hapbeat/hapbeat-unity-sdk.git#v1.0.1"`
2. 環境変数 `HAPBEAT_DEMO_PROCEDURAL_HANDS=1` を設定する（再配布できない手のモデルの代わりに、簡易の手でビルドする）

```powershell
$env:HAPBEAT_DEMO_PROCEDURAL_HANDS='1'
& "C:\Program Files\Unity\Hub\Editor\6000.0.59f2\Editor\Unity.exe" -batchmode -quit -projectPath unity\demo-hub -buildTarget Android -executeMethod Hapbeat.DemoHub.Editor.HubProject.BuildApk -logFile -
adb install -r unity\demo-hub\Builds\hapbeat-demo-hub.apk
```

### 5.3 自分のアプリを対応させる（AI に頼む）

自分の Unity プロジェクトを開いた AI のコーディングエージェント（Claude Code など）に、次の文をそのまま貼る。`<...>` の 2 か所だけ書き換える。

```text
この Unity プロジェクト（Quest 向けの VR アプリ）を、Hapbeat の Demo Hub から起動・切り替えできるようにしてください。

先に読むもの（https://github.com/hapbeat/hapbeat-demos の master）:
- README.md の「5. 自分のアプリを Demo Hub に対応させる」
- unity/packages/com.hapbeat.demo-switch/README.md
- unity/packages/com.hapbeat.demo-switch/Runtime/DemoSessionModels.cs（記述ファイルの検証の規則）

このアプリの demo ID: <英小文字・数字・ハイフンの ID。例 my-app>
Hub に出す名前: <日本語の名前 / 英語の名前>

やること（この 3 つだけ。ゲームのコードは変えない）:
1. Packages/manifest.json の dependencies に次を足す。
   "com.hapbeat.demo-switch": "https://github.com/hapbeat/hapbeat-demos.git?path=unity/packages/com.hapbeat.demo-switch#627a18a503796f1429c3e5d3bb3007d6c95f6842"
2. Assets/Resources/HapbeatDemoSwitchSettings.asset を作る。Unity をバッチモードで次のように実行する（Editor が開いていれば先に閉じてもらう）。
   Unity.exe -batchmode -quit -projectPath . -executeMethod Hapbeat.DemoSwitch.Editor.DemoSwitchSettingsConfigurator.ConfigureFromCommandLine -demoSwitchCurrentDemo <demo ID> -demoSwitchTarget demo_hub jp.hapbeat.demohub com.unity3d.player.UnityPlayerGameActivity
   できたアセットで、Receiver Enabled・Allow Unsigned On Isolated Lan・Pause Menu が ON、Port が 7710、Shared Secret が空であることを確かめ、違えば直す。
3. Assets/StreamingAssets/hapbeat-demo-session.json を作る（demo_id は 2 と同じ）。
   {"version":1,"demo_id":"<demo ID>","title":{"ja":"<日本語の名前>","en":"<英語の名前>"},"supports":{"haptics_toggle":false},"options":[]}

守ること:
- demo ID に次は使わない（予約済み）: demo_hub, volley, boxing, handdemo, trex-encounter, safety-mill, energy-duel, fps, morph
- Player Settings の Internet Access を Require にする。AndroidManifest は手で書き換えない（package が自動で足す）。
- この package を入れると、目の高さが床から 1.65 m に揃えられる（XR Origin が上下に動く）。座って遊ぶアプリ・MR のアプリなど、影響がありそうなら作業の前に知らせる。
- ビルドと実機へのインストールは頼まれるまでしない。

終わったら、変えたファイル、コンパイルのエラーの有無、人が実機で確かめること（README の 5.4）を報告してください。
```

体験の終わりに完了画面を出す、一時停止でゲームを止める、設定（難易度など）を Hub から選べるようにする、といった連携は任意で、C# を少し足す（`IDemoSessionHost` の実装と `DemoSession.RegisterHost`、`DemoSession.ShowCompletion()`、記述ファイルの `options`）。上の文に「体験が終わったら完了画面を出して」などと足せばよい。詳しくは [Demo Switch package の README](unity/packages/com.hapbeat.demo-switch/README.md) の「Demo Session」。

Unreal のアプリは [`unreal/plugins/HapbeatDemoSession`](unreal/plugins/HapbeatDemoSession/README.md) を使う（`hapbeat-unreal-sdk` の plugin が必要）。手順は同 README の「Using it in a demo」。

### 5.4 実機で確かめる

1. 自分のアプリを Android（ARM64）でビルドし、`adb install -r <自分の APK>` で Quest に入れる。
2. Quest で Demo Hub を起動し直す。「管理」を 1 秒長押し →「デモのタイル」で、自分のアプリを「表示する」にする（新しいアプリは、最初は Hub のトップに出ない）。
3. Hub のタイルから自分のアプリが始まること、左手のメニュー操作（手のひらを手前に向けてつまむ）の「Hub に戻る」で Hub に戻ることを確かめる。
4. スマホのリモコンで Quest を選び、「デモ」タブに自分のアプリの名前が出ること、「起動」で始まることを確かめる。

### 5.5 今の制限

- リモコンに登録の無いアプリは、名前だけのタイルになる。サムネイル、設定の変更、QR での取り込み、Hapbeat の宛先の書き込みは使えない。使うには `android/demo-remote/shared/src/main/java/com/hapbeat/demoremote/DemoCatalog.kt` の表に足して、リモコンを作り直す。
- リモコンは、Quest に adb で接続すると境界（ガーディアン）を無効にする（既定。設定の「adb 接続時に境界を無効化」で切り替える）。体験の場所の安全は、スタッフが確かめること。
- 署名なしモードでは、同じ LAN の誰でも操作できる。外から切り離したデモ専用の Wi-Fi で使う。
- 対象は Meta Quest 2 / 3 / 3S。ほかの HMD は未確認。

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
