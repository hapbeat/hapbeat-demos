package com.hapbeat.demoremote.data

import com.hapbeat.demoremote.protocol.JsonArray
import com.hapbeat.demoremote.protocol.JsonException
import com.hapbeat.demoremote.protocol.JsonNumber
import com.hapbeat.demoremote.protocol.JsonObject
import com.hapbeat.demoremote.protocol.MiniJson

/**
 * The phone's one QR import slot: the presets of the last QR / link taken in (a visitor's playlist), replaced by each
 * new import. Hub presets 1..3 are the staff's own and never written from a QR; an import is started as a plan that the
 * Hub does not store (HUB_START, or the Hub start extra `steps` over adb). Pure Kotlin so it runs in JVM unit tests.
 */
object QrImport {
    private const val VERSION = 1

    /** 本数 choices of the confirmation: the first n demos of the playlist, [ALL] = every one. */
    const val ALL = 0
    val PLAY_COUNTS = listOf(3, 4, ALL)
    const val DEFAULT_PLAY_COUNT = 4

    fun isPlayCount(value: Int): Boolean = value in PLAY_COUNTS

    /** "3" / "4" / "すべて". */
    fun playCountText(value: Int): String = if (value == ALL) "すべて" else value.toString()

    /** How many of [steps] a start with [count] plays: the first [count] ([ALL]: all of them). */
    fun playedCount(steps: List<PresetStep>, count: Int): Int = if (count == ALL) steps.size else minOf(count, steps.size)

    /** The steps a start with [count] plays, in the playlist order. */
    fun playedSteps(steps: List<PresetStep>, count: Int): List<PresetStep> = steps.take(playedCount(steps, count))

    fun encode(presets: List<RemotePreset>): String = MiniJson.write(linkedMapOf(
        "version" to VERSION,
        "presets" to presets.map { PresetTransfer.presetJson(it) },
    ))

    /**
     * The stored slot, checked again like an import (schema of each preset, allow list, option tables; per-demo options
     * taken out). Null when empty or when anything no longer passes (for example a demo removed from this app).
     */
    fun decode(text: String): TransferResult.Accepted? {
        if (text.isEmpty()) return null
        val root = try { MiniJson.parse(text) } catch (_: JsonException) { return null }
        val fields = (root as? JsonObject)?.fields ?: return null
        if ((fields["version"] as? JsonNumber)?.longOrNull() != VERSION.toLong()) return null
        val items = (fields["presets"] as? JsonArray)?.items ?: return null
        if (items.isEmpty() || items.size > PresetTransfer.MAX_PRESETS) return null
        val presets = items.map { PresetTransfer.readPreset(it) ?: return null }
        return PresetTransfer.checkDemos(presets) as? TransferResult.Accepted
    }
}
