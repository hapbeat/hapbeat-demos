package com.hapbeat.demoremote.data

import com.hapbeat.demoremote.DemoCatalog
import com.hapbeat.demoremote.StatusPart
import com.hapbeat.demoremote.StatusParts
import com.hapbeat.demoremote.StatusTone
import com.hapbeat.demoremote.protocol.AuthConfig
import com.hapbeat.demoremote.protocol.DemoSwitchMessage
import com.hapbeat.demoremote.protocol.DemoSwitchProtocol

/** One demo installed on the Hub (a Hub catalog entry): [title] is the Hub's display name, [visible] shown as a top tile. */
data class HubDemo(val demoId: String, val title: String, val visible: Boolean)

/**
 * The Hub-wide settings of the manage screen as last read with HUB_SETTINGS_GET (demo-switch-control.md「Hub settings」).
 * [player] / [group]: this headset's device address (-1 = not specified), read only. [demos]: all installed demos.
 */
data class HubSettingsSnapshot(
    val revision: Long,
    val hapticsUi: Boolean,
    val recenterUi: Boolean,
    val handStyle: String,
    /** 0..100 in steps of 10 (`narration_volume` of every launch). */
    val narrationVolume: Int,
    val staffWaiting: Boolean,
    val player: Int,
    val group: Int,
    val demos: List<HubDemo>,
    /** `haptics_delivery` of every launch (`stream` / `fire`); null from a Hub built before it (not shown, not sent). */
    val hapticsDelivery: String? = null,
)

/** Outcome of reading the Hub-wide settings. */
sealed interface HubSettingsRead {
    data class Read(val settings: HubSettingsSnapshot) : HubSettingsRead
    /** A page got no HUB_SETTINGS (the Hub is not running, too old, or the reply was lost). */
    data object NoResponse : HubSettingsRead
    /** The pages do not fit together (wrong from, more demos than demo_count, an empty page) or the revision kept changing. */
    data object Inconsistent : HubSettingsRead
}

/**
 * Reading and checking the Hub-wide settings over Demo Switch (HUB_SETTINGS_GET / HUB_SETTINGS / HUB_SETTINGS_SET).
 * Pure Kotlin so the paging and validation rules run in JVM unit tests.
 */
object HubSettingsAccess {
    /** Restarts from 0 after a revision change at most this often before giving up. */
    const val MAX_REVISION_RESTARTS = 3

    /**
     * Reads the settings page by page: asks [fetch] from `from` = demos read so far until `demo_count` demos are in.
     * A revision change between pages starts again from 0. An empty page before `demo_count` cannot advance, so it is
     * inconsistent (one demo entry always fits in a datagram).
     */
    suspend fun read(fetch: suspend (from: Int) -> DemoSwitchMessage.HubSettings?): HubSettingsRead {
        var restarts = 0
        var revision: Long? = null
        val demos = mutableListOf<HubDemo>()
        while (true) {
            val from = demos.size
            val page = fetch(from) ?: return HubSettingsRead.NoResponse
            if (page.from != from) return HubSettingsRead.Inconsistent
            if (revision != null && page.revision != revision) {
                if (++restarts > MAX_REVISION_RESTARTS) return HubSettingsRead.Inconsistent
                revision = null
                demos.clear()
                continue
            }
            revision = page.revision
            if (from < page.demoCount && page.demos.isEmpty()) return HubSettingsRead.Inconsistent
            demos += page.demos
            if (demos.size > page.demoCount) return HubSettingsRead.Inconsistent
            if (demos.size == page.demoCount) {
                return HubSettingsRead.Read(HubSettingsSnapshot(
                    page.revision, page.hapticsUi, page.recenterUi, page.handStyle, page.narrationVolume, page.staffWaiting, page.player, page.group,
                    demos.toList(), page.hapticsDelivery,
                ))
            }
        }
    }

    /** The demos shown as tiles, in the Hub's order: the `visible_demos` of HUB_SETTINGS_SET. */
    fun visibleDemos(demos: List<HubDemo>): List<String> = demos.filter { it.visible }.map { it.demoId }

    /** Why [settings] cannot be written with HUB_SETTINGS_SET, or null: a known hand style, a narration volume and the 1024-byte limit. */
    fun problem(controllerId: String, settings: HubSettingsSnapshot): String? {
        if (settings.handStyle !in DemoSwitchProtocol.HAND_STYLES) return "手の見た目が正しくありません"
        if (settings.narrationVolume !in DemoSwitchProtocol.NARRATION_VOLUMES) return "ナレーション音量が正しくありません"
        if (settings.hapticsDelivery != null && settings.hapticsDelivery !in DemoSwitchProtocol.HAPTICS_DELIVERIES) return "触覚の送り方が正しくありません"
        if (worstCaseBytes(controllerId, settings) > DemoSwitchProtocol.MAX_PAYLOAD_BYTES) return "表示するデモが多すぎて送れません（Hub で変更してください）"
        return null
    }

    /** Bytes of the HUB_SETTINGS_SET for [settings] with the largest sequence and an `auth` field. */
    fun worstCaseBytes(controllerId: String, settings: HubSettingsSnapshot): Int = DemoSwitchProtocol.buildHubSettingsSet(
        controllerId, DemoSwitchProtocol.MAX_SEQ, settings.hapticsUi, settings.recenterUi, settings.handStyle,
        settings.narrationVolume, settings.staffWaiting, visibleDemos(settings.demos), WORST_CASE_AUTH, settings.hapticsDelivery,
    ).toByteArray(Charsets.UTF_8).size

    /**
     * The values of the HUB_SETTINGS_SET [sent] that the Hub does not hold in [read] (the settings read again after READY),
     * as Japanese names; empty when the Hub holds all of them. The haptics delivery counts only when it was sent.
     */
    fun mismatch(sent: HubSettingsSnapshot, read: HubSettingsSnapshot): List<String> = buildList {
        if (read.hapticsUi != sent.hapticsUi) add("触覚ボタン")
        if (read.recenterUi != sent.recenterUi) add("視線リセットボタン")
        if (read.handStyle != sent.handStyle) add("手の見た目")
        if (read.narrationVolume != sent.narrationVolume) add("ナレーション音量")
        if (sent.hapticsDelivery != null && read.hapticsDelivery != sent.hapticsDelivery) add("触覚の送り方")
        if (read.staffWaiting != sent.staffWaiting) add("スタッフ待機モード")
        if (visibleDemos(read.demos) != visibleDemos(sent.demos)) add("トップに出すデモ")
    }

    /** "本体保存（FIRE）" / "ストリーム" for a `haptics_delivery` value; null for a Hub without it. */
    fun deliveryText(value: String?): String? = when (value) {
        DemoSwitchProtocol.HAPTICS_DELIVERY_FIRE -> "本体保存（FIRE）"
        DemoSwitchProtocol.HAPTICS_DELIVERY_STREAM -> "ストリーム"
        else -> null
    }

    /**
     * The status line of the haptics delivery, always named as a setting (STATE does not carry the value a demo received):
     * MORPH in front ([frontDemoId]) uses its own per-demo `haptics_mode` ([morphOnHub]: the Hub's stored MORPH settings, null
     * while not read; a missing key is the descriptor default), any other demo the Hub's setting ([hub], null while not read).
     */
    fun deliveryStatus(frontDemoId: String?, hub: HubSettingsSnapshot?, morphOnHub: Map<String, String>?): String =
        deliveryStatusParts(frontDemoId, hub, morphOnHub).joinToString("") { it.text }

    /** [deliveryStatus] as "<setting>: " and the value, coloured by [StatusParts.delivery] (FIRE and stream differ). */
    fun deliveryStatusParts(frontDemoId: String?, hub: HubSettingsSnapshot?, morphOnHub: Map<String, String>?): List<StatusPart> {
        if (frontDemoId == DemoCatalog.MORPH_ID) {
            val option = DemoCatalog.optionsFor(DemoCatalog.MORPH_ID).first { it.id == MORPH_HAPTICS_MODE }
            val label = StatusParts.plain("MORPH の触覚の方式（デモの設定）: ")
            if (morphOnHub == null) return listOf(label, StatusPart("未取得", StatusTone.WARN))
            val value = morphOnHub[option.id] ?: option.default
            return listOf(label, StatusPart(option.values.firstOrNull { it.value == value }?.label ?: value, StatusParts.delivery(value)))
        }
        val label = StatusParts.plain("触覚の送り方（Hub の設定）: ")
        if (hub == null) return listOf(label, StatusPart("未取得", StatusTone.WARN))
        return listOf(label, StatusPart(deliveryText(hub.hapticsDelivery) ?: "この Hub は未対応", StatusParts.delivery(hub.hapticsDelivery)))
    }

    private const val MORPH_HAPTICS_MODE = "haptics_mode"

    /** "プレイヤー 1・グループ 指定なし" for the device address read by the Hub. */
    fun addressText(player: Int, group: Int): String {
        val axis = { v: Int -> if (v < 0) "指定なし" else v.toString() }
        return "プレイヤー ${axis(player)}・グループ ${axis(group)}"
    }

    /** Any secret: the auth field is always 64 hex characters. */
    private val WORST_CASE_AUTH = AuthConfig(secret = "worst-case", allowUnsigned = false)
}
