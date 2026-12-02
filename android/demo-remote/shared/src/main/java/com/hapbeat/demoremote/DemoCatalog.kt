package com.hapbeat.demoremote

import com.hapbeat.demoremote.data.HubDemo
import com.hapbeat.demoremote.data.PresetStep
import com.hapbeat.demoremote.protocol.DemoSwitchMessage
import com.hapbeat.demoremote.protocol.MiniJson

/** One value of a demo option ([label]: the descriptor's Japanese label). */
data class OptionValue(val value: String, val label: String)

/**
 * One option of a demo's descriptor (`options[]`): [id], Japanese [label], [default] and the allowed [values].
 * [whenValues] mirrors the descriptor's `when`: the option applies only while each referenced option has one of
 * the listed values (demo-session.md: otherwise it is left out of the ticket). [device] mirrors `"scope": "device"`:
 * this headset's per-demo adjustment, set only in the Hub's per-demo settings (デモタブ), never in a preset or plan step.
 */
data class DemoOption(
    val id: String, val label: String, val default: String, val values: List<OptionValue>,
    val whenValues: Map<String, Set<String>> = emptyMap(), val device: Boolean = false,
)

/**
 * Fixed demo table. adb launches only these packages; nothing received from the
 * network is ever used as a package name or shell command.
 * [options]: copy of the demo's descriptor options, the only option keys and values sent to the Hub.
 * [thumbnail]: path under `assets/` of the button image (null = name only).
 */
data class DemoApp(
    val demoId: String, val label: String, val packageName: String, val options: List<DemoOption> = emptyList(),
    val thumbnail: String? = null,
)

object DemoCatalog {
    const val HUB_ID = "demo_hub"
    const val VOLLEY_ID = "volley"
    const val ENERGY_DUEL_ID = "energy-duel"
    const val MORPH_ID = "morph"
    const val MORPH_PACKAGE = "com.SpeedOfDarkMusic.morphmr"

    // Descriptor options copied from each demo's hapbeat-demo-session.json (Unity: Assets/StreamingAssets,
    // Unreal: Config/HapbeatDemoSession). Update together with the descriptor.
    private val ENERGY_DUEL_OPTIONS = listOf(
        DemoOption("tutorial", "チュートリアル", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし"))),
        DemoOption("round_seconds", "試合の長さ", "30", listOf(OptionValue("30", "30秒"), OptionValue("60", "60秒"))),
        DemoOption("difficulty", "相手の強さ", "normal", listOf(OptionValue("normal", "ふつう"), OptionValue("strong", "強い"))),
        DemoOption("mode", "モード", "match", listOf(OptionValue("match", "試合"), OptionValue("free", "フリープレイ"))),
        DemoOption("aim_assist", "照準補正", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし"))),
    )
    private val FPS_OPTIONS = listOf(
        DemoOption("tutorial", "チュートリアル", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし"))),
    )
    private val VOLLEY_OPTIONS = listOf(
        DemoOption("scene", "モード", "block", listOf(
            OptionValue("block", "スパイク＋ブロック"), OptionValue("match", "6人制の試合"), OptionValue("receive", "レシーブ"),
        )),
        DemoOption("tutorial", "チュートリアル", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし")),
            whenValues = mapOf("scene" to setOf("block", "receive"))),
        DemoOption("points", "点数", "4", listOf(OptionValue("3", "3点先取"), OptionValue("4", "4点先取"), OptionValue("5", "5点先取"), OptionValue("7", "7点先取")),
            whenValues = mapOf("scene" to setOf("block", "receive", "match"))),
    )
    private val BOXING_OPTIONS = listOf(
        DemoOption("tutorial", "チュートリアル", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし"))),
        DemoOption("round", "ラウンド", "55", listOf(OptionValue("30", "30秒"), OptionValue("55", "55秒"))),
        // The cut in dB as a non-negative number ("3" = -3 dB): option values cannot start with "-". 3 dB steps to -24 dB. scope device.
        DemoOption("haptics_db", "触覚の強さ", "3", listOf(OptionValue("0", "0 dB"), OptionValue("3", "-3 dB"), OptionValue("6", "-6 dB"), OptionValue("9", "-9 dB"), OptionValue("12", "-12 dB"), OptionValue("15", "-15 dB"), OptionValue("18", "-18 dB"), OptionValue("24", "-24 dB")),
            device = true),
    )
    // MORPH: its music haptics (stream / fire / off) is its own device option, not the Hub's haptics delivery.
    private val MORPH_OPTIONS = listOf(
        DemoOption("experience", "体験の内容", "tutorial", listOf(OptionValue("tutorial", "チュートリアル"), OptionValue("free", "自由に遊ぶ"))),
        DemoOption("song", "曲", "menu", listOf(OptionValue("menu", "メニューで選ぶ"), OptionValue("dispak", "DISPAK"), OptionValue("kodomo", "KODOMO")),
            whenValues = mapOf("experience" to setOf("free"))),
        DemoOption("duration", "体験の長さ", "5", listOf(OptionValue("3", "3分"), OptionValue("5", "5分"), OptionValue("10", "10分"), OptionValue("none", "区切らない")),
            whenValues = mapOf("experience" to setOf("free"))),
        DemoOption("haptics_mode", "触覚の方式", "stream", listOf(
            OptionValue("stream", "ストリーム（ステムの音）"), OptionValue("fire", "FIRE（Kit の打撃）"), OptionValue("off", "音楽の触覚なし"),
        ), device = true),
        DemoOption("haptics_db", "触覚の強さ", "6", listOf(OptionValue("0", "0 dB"), OptionValue("3", "-3 dB"), OptionValue("6", "-6 dB"), OptionValue("9", "-9 dB"), OptionValue("12", "-12 dB"), OptionValue("18", "-18 dB"), OptionValue("24", "-24 dB")),
            device = true),
        DemoOption("haptics_offset", "触覚のタイミング", "0", listOf(
            OptionValue("early40", "40 ms 早く"), OptionValue("early20", "20 ms 早く"), OptionValue("0", "そのまま"), OptionValue("late20", "20 ms 遅く"),
            OptionValue("late40", "40 ms 遅く"), OptionValue("late60", "60 ms 遅く"), OptionValue("late80", "80 ms 遅く"),
        ), device = true),
        DemoOption("wrist_haptics", "手首の触覚", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし")), device = true),
        DemoOption("interactions", "操作の触覚", "on", listOf(OptionValue("on", "あり"), OptionValue("off", "なし")), device = true),
    )

    val apps: List<DemoApp> = listOf(
        DemoApp(HUB_ID, "Demo Hub", HUB_PACKAGE),
        DemoApp(VOLLEY_ID, "Volley", "jp.hapbeat.volley", VOLLEY_OPTIONS, thumbnail = "thumbs/volley.webp"),
        DemoApp("boxing", "Boxing", "com.hapbeat.boxing", BOXING_OPTIONS, thumbnail = "thumbs/boxing.webp"),
        DemoApp("handdemo", "Hand Demo", "com.Hapbeat.HapticHandDemo_G2", thumbnail = "thumbs/handdemo.webp"),
        DemoApp("trex-encounter", "T-Rex Encounter", "com.hapbeat.trexencounter", thumbnail = "thumbs/trex-encounter.webp"),
        DemoApp("safety-mill", "Safety Mill", "com.hapbeat.safetymill", thumbnail = "thumbs/safety-mill.webp"),
        DemoApp(ENERGY_DUEL_ID, "Energy Duel", "jp.hapbeat.energyduel", ENERGY_DUEL_OPTIONS, thumbnail = "thumbs/energy-duel.webp"),
        DemoApp("fps", "FPS", "com.hapbeat.fpsdemo", FPS_OPTIONS, thumbnail = "thumbs/fps.webp"),
        DemoApp(MORPH_ID, "MORPH", MORPH_PACKAGE, MORPH_OPTIONS, thumbnail = "thumbs/morph.webp"),
    )

    val hub: DemoApp get() = apps.first { it.demoId == HUB_ID }

    /** Display name for a demo ID: this table, else the Hub's display name from [hubDemos], else the ID as-is. */
    fun labelFor(demoId: String?, hubDemos: List<HubDemo>? = null): String = apps.firstOrNull { it.demoId == demoId }?.label
        ?: hubDemos?.firstOrNull { it.demoId == demoId }?.title ?: (demoId ?: "-")

    /** Demo IDs that can start a one-demo Hub session (everything but the Hub itself). */
    val sessionApps: List<DemoApp> get() = apps.filter { it.demoId != HUB_ID }

    /**
     * Demos offered for a session or a preset: the demos installed on the Hub ([hubDemos], from HUB_SETTINGS) in the
     * Hub's order, or this table's session demos while the Hub's list is unknown. A demo this table does not know is
     * offered under the Hub's display name with no package (adb cannot start it) and no options (the demo's defaults).
     */
    fun sessionCandidates(hubDemos: List<HubDemo>?): List<DemoApp> = hubDemos?.map { demo ->
        sessionApps.firstOrNull { it.demoId == demo.demoId } ?: DemoApp(demo.demoId, demo.title, packageName = "")
    } ?: sessionApps

    /** Descriptor options of a session demo (empty for unknown IDs). */
    fun optionsFor(demoId: String): List<DemoOption> = sessionApps.firstOrNull { it.demoId == demoId }?.options.orEmpty()

    /** True when [option]'s `when` holds for the chosen [values] (a missing key counts as its default). */
    fun isActive(demoId: String, option: DemoOption, values: Map<String, String>): Boolean =
        option.whenValues.all { (ref, allowed) ->
            val current = values[ref] ?: optionsFor(demoId).firstOrNull { it.id == ref }?.default
            current in allowed
        }

    /** Descriptor options that currently apply (see [DemoOption.whenValues]). */
    fun activeOptionsFor(demoId: String, values: Map<String, String>): List<DemoOption> =
        optionsFor(demoId).filter { isActive(demoId, it, values) }

    /** The options a preset or plan step offers: those that apply, without the [DemoOption.device] ones. */
    fun stepOptionsFor(demoId: String, values: Map<String, String>): List<DemoOption> =
        activeOptionsFor(demoId, values).filter { !it.device }

    /** The value shown as chosen for [option]: the one in [values], else the descriptor default. */
    fun chosenValue(option: DemoOption, values: Map<String, String>): String = values[option.id] ?: option.default

    /**
     * [values] with [value] chosen for [option]. The descriptor default is stored as a missing key (the demo uses its
     * default then, and the summary stays empty), so choosing it removes the key.
     */
    fun withChoice(values: Map<String, String>, option: DemoOption, value: String): Map<String, String> =
        if (value == option.default) values - option.id else values + (option.id to value)

    /**
     * [values] of a step without keys whose option does not apply and without [DemoOption.device] options (a step never
     * holds them, demo-session.md「デモごとの設定」); this is what goes to the Hub in a step.
     */
    fun applicableOptions(demoId: String, values: Map<String, String>): Map<String, String> {
        val active = stepOptionsFor(demoId, values).map { it.id }.toSet()
        return values.filterKeys { it in active }
    }

    /** "Boxing の触覚の強さ" for each [DemoOption.device] option in [options] of [demoId] (what a preset drops). */
    fun deviceOptionLabels(demoId: String, options: Map<String, String>): List<String> =
        optionsFor(demoId).filter { it.device && it.id in options }.map { "${labelFor(demoId)} の${it.label}" }

    /** "チュートリアル: なし、モード: 試合" for the options that are set (empty when all are the descriptor default). */
    fun optionSummary(demoId: String, options: Map<String, String>): String = activeOptionsFor(demoId, options).mapNotNull { option ->
        val value = options[option.id] ?: return@mapNotNull null
        "${option.label}: ${option.values.firstOrNull { it.value == value }?.label ?: value}"
    }.joinToString("、")

    /** Identifier / option value patterns of demo-session.md (demo-remote-preset.schema.json). */
    val IDENTIFIER = Regex("^[a-z0-9][a-z0-9._-]{0,63}$")
    val OPTION_VALUE = Regex("^[a-z0-9][a-z0-9._-]{0,31}$")
    const val MAX_OPTIONS = 8

    /**
     * Throws IllegalArgumentException unless [demoId] is a session demo and every option key / value is in its
     * descriptor table. The patterns are checked first, so nothing outside `[a-z0-9._-]` gets further.
     */
    fun requireValidStep(demoId: String, options: Map<String, String>) {
        require(IDENTIFIER.matches(demoId))
        require(options.size <= MAX_OPTIONS)
        options.forEach { (key, value) -> require(IDENTIFIER.matches(key) && OPTION_VALUE.matches(value)) }
        require(sessionApps.any { it.demoId == demoId })
        val table = optionsFor(demoId)
        options.forEach { (key, value) -> require(table.any { o -> o.id == key && o.values.any { it.value == value } }) }
    }

    const val HUB_PACKAGE = "jp.hapbeat.demohub"
    private const val HUB_COMPONENT = "$HUB_PACKAGE/com.unity3d.player.UnityPlayerGameActivity"
    private const val HUB_START_EXTRA = "com.hapbeat.demo_hub.start"

    /**
     * Starts a one-demo Demo Session through the Hub's external start extra (demo-session.md「Hub を外部から起動して
     * セッションを始める」) with descriptor [options] (empty = all defaults). Hub presets are started with PRESET_START.
     */
    fun hubSessionCommand(demoId: String, options: Map<String, String> = emptyMap()): String {
        requireValidStep(demoId, options)
        val applicable = applicableOptions(demoId, options)
        val json = MiniJson.write(linkedMapOf<String, Any?>("version" to 1, "demo_id" to demoId).apply {
            if (applicable.isNotEmpty()) put("options", LinkedHashMap(applicable))
        })
        return "am start -n $HUB_COMPONENT --es $HUB_START_EXTRA ${shellQuote(json)}"
    }

    /**
     * Starts a Demo Session of [steps] (a plan that is not stored on the Hub, like a QR import) through the Hub's external
     * start extra `steps` (demo-session.md「Hub を外部から起動してセッションを始める」). Each step is checked like a preset
     * step; options a step does not set are the descriptor defaults.
     */
    fun hubPlanCommand(steps: List<PresetStep>): String {
        require(steps.size in 1..32)
        steps.forEach { requireValidStep(it.demoId, it.options) }
        val json = MiniJson.write(linkedMapOf<String, Any?>(
            "version" to 1,
            "steps" to steps.map { step ->
                linkedMapOf<String, Any?>("demo_id" to step.demoId).apply {
                    val applicable = applicableOptions(step.demoId, step.options)
                    if (applicable.isNotEmpty()) put("options", LinkedHashMap(applicable))
                    if (step.retry) put("retry", true)
                }
            },
        ))
        return "am start -n $HUB_COMPONENT --es $HUB_START_EXTRA ${shellQuote(json)}"
    }

    /**
     * One POSIX single-quoted shell word (' becomes '\''). Validated values cannot contain a quote; this is
     * defense in depth on top of the pattern check (demo-session.md).
     */
    fun shellQuote(value: String): String = "'" + value.replace("'", "'\\''") + "'"

    /**
     * Shell command (ending in "; ") that force-stops every running demo of [apps] except [targetPackage]. A start
     * through adb bypasses the hand-over, so the previous demo would stay alive in the background holding UDP 7710
     * (demo-switch-control.md: bound while the process lives) and the next demo could not bind it.
     */
    fun stopOtherDemosCommand(targetPackage: String): String {
        val others = apps.map { it.packageName }.filter { it.isNotEmpty() && it != targetPackage }.distinct()
        if (others.isEmpty()) return ""
        return "for p in ${others.joinToString(" ")}; do pidof \$p >/dev/null && am force-stop \$p; done; "
    }

    /** Shell command that resolves the launcher activity of [app] and starts it. */
    fun launchCommand(app: DemoApp): String =
        "c=\$(cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER " +
            "${app.packageName} | tail -n 1) && am start -n \"\$c\""

    /**
     * Shell command that force-stops [app] (and the other running demos) and starts it again: for a receiver that gave
     * up its UDP 7710 bind retry (before the retry continued in the foreground) and stays silent in front.
     */
    fun restartCommand(app: DemoApp): String =
        "am force-stop ${app.packageName}; " + stopOtherDemosCommand(app.packageName) + launchCommand(app)
}

/** One CONTROL button: action + scene_id (empty except for scene). [demoId]: only for that foreground demo. */
data class ControlAction(val label: String, val action: String, val sceneId: String = "", val demoId: String? = null)

/**
 * A titled row group on the 操作 tab. [stateful]: its buttons depend on the demo's STATE, and a fixed line under the
 * group says why they cannot be pressed.
 */
data class ControlGroup(val title: String, val actions: List<ControlAction>, val stateful: Boolean = false)

object ControlCatalog {
    val menuOpen = ControlAction("メニューを開く", "menu_open")

    /** CONTROL `recenter`: in 進行 on the 操作 tab (0.1.0-d14: little used at XR Kaigi 2026, so out of the header). */
    val recenter = ControlAction("視線リセット", "recenter")

    /**
     * CONTROL `haptics_test` (any Hub screen). In the header (0.1.0-d14, used often at XR Kaigi 2026) and on the Hub settings
     * screen, not in a group. From 0.1.0-d15 a press plays the positions one by one ([HapticsTestSequence], [hubHapticsTestAt]).
     */
    val hubHapticsTest = ControlAction("触覚テスト（首 → 右手 → 左手）", "haptics_test", demoId = DemoCatalog.HUB_ID)

    /** One position of the 触覚テスト: 100 Hz for 0.6 s to that position of the HMD's Hapbeat address only. */
    fun hubHapticsTestAt(step: HapticsTestStep) =
        ControlAction("触覚テスト（${step.label}）", "haptics_test", step.position, DemoCatalog.HUB_ID)

    val groups: List<ControlGroup> = listOf(
        ControlGroup("進行", listOf(
            ControlAction("チュートリアル開始", "tutorial_start"),
            ControlAction("最初から", "restart"),
            menuOpen,
            ControlAction("メニューを閉じる", "menu_close"),
            ControlAction("次へ", "session_next"),
            recenter,
        ), stateful = true),
        ControlGroup("触覚", listOf(
            ControlAction("触覚 ON", "haptics_on"),
            ControlAction("触覚 OFF", "haptics_off"),
        )),
        ControlGroup("HMD 内のボタン表示", listOf(
            ControlAction("触覚ボタン 表示", "haptics_ui_show"),
            ControlAction("触覚ボタン 非表示", "haptics_ui_hide"),
            ControlAction("リセットボタン 表示", "recenter_ui_show"),
            ControlAction("リセットボタン 非表示", "recenter_ui_hide"),
        )),
        ControlGroup("手の見た目", listOf(
            ControlAction("ゴースト", "hand_style_ghost"),
            ControlAction("肌", "hand_style_skin"),
        ), stateful = true),
        ControlGroup("Hub", listOf(
            ControlAction("トップへ", "hub_top", demoId = DemoCatalog.HUB_ID),
            ControlAction("最初から（同じプラン）", "hub_replay", demoId = DemoCatalog.HUB_ID),
        ), stateful = true),
        ControlGroup("Volley", listOf(
            // Same IDs as the Volley descriptor's scenes (block is its default).
            ControlAction("スパイク＋ブロック", "scene", "block", DemoCatalog.VOLLEY_ID),
            ControlAction("6人制の試合", "scene", "match", DemoCatalog.VOLLEY_ID),
            ControlAction("レシーブ", "scene", "receive", DemoCatalog.VOLLEY_ID),
        )),
        ControlGroup("Energy Duel", listOf(
            ControlAction("チュートリアル", "scene", "tutorial", DemoCatalog.ENERGY_DUEL_ID),
            ControlAction("試合", "scene", "match", DemoCatalog.ENERGY_DUEL_ID),
            ControlAction("フリープレイ", "scene", "free", DemoCatalog.ENERGY_DUEL_ID),
        )),
    )

    /** CONTROL `hub_top`: closes the Hub's manage screen (also offered where a manage screen blocks a write). */
    val hubTop = ControlAction("管理画面を閉じる", "hub_top", demoId = DemoCatalog.HUB_ID)

    /** Actions that leave the current scene or demo: READY comes after a launch, so they wait as long as SWITCH. */
    val LAUNCHING_ACTIONS = setOf("session_next", "hub_replay")

    /**
     * Why [control] cannot be sent to the demo [state] describes (the last STATE, null = none), or null. Only the
     * STATE-dependent actions are checked here; a missing optional field counts as "not supported / unknown".
     */
    fun unavailableReason(control: ControlAction, state: DemoSwitchMessage.State?): String? = when (control.action) {
        "hand_style_ghost", "hand_style_skin" -> when {
            state == null -> STATE_UNKNOWN
            state.handStyle == null -> "このデモは共通の手を使っていないか、手の見た目の切替に未対応です"
            else -> null
        }
        "session_next" -> when {
            state == null -> STATE_UNKNOWN
            state.stepIndex < 0 -> "セッション中（Hub から始めたデモ）だけ使えます"
            else -> null
        }
        "hub_top" -> when {
            state == null -> STATE_UNKNOWN
            state.currentDemoId != DemoCatalog.HUB_ID -> "Hub が前面のときだけ使えます"
            state.screen == null -> "Hub の画面が分かりません（Hub の版が古い）"
            state.screen == "main" -> "Hub はトップ画面です"
            else -> null
        }
        "hub_replay" -> when {
            state == null -> STATE_UNKNOWN
            state.currentDemoId != DemoCatalog.HUB_ID -> "Hub が前面のときだけ使えます"
            state.screen != "completion" -> "Hub の終了画面が出ているときだけ使えます"
            else -> null
        }
        "haptics_test" -> when {
            state == null -> STATE_UNKNOWN
            state.currentDemoId != DemoCatalog.HUB_ID -> "Hub が前面のときだけ使えます"
            else -> null
        }
        else -> null
    }

    private const val STATE_UNKNOWN = "デモの状態が分かりません（状態問い合わせに応答なし）"
}
