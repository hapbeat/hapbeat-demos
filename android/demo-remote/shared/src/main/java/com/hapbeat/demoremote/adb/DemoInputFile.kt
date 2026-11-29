package com.hapbeat.demoremote.adb

import com.hapbeat.demoremote.DemoApp
import com.hapbeat.demoremote.DemoCatalog
import com.hapbeat.demoremote.StatusPart
import com.hapbeat.demoremote.StatusTone
import com.hapbeat.demoremote.protocol.JsonBool
import com.hapbeat.demoremote.protocol.JsonException
import com.hapbeat.demoremote.protocol.JsonNumber
import com.hapbeat.demoremote.protocol.JsonObject
import com.hapbeat.demoremote.protocol.MiniJson

/** One demo's `hapbeat-demo-input.json` as read with `cat`. */
sealed interface DemoInputRead {
    /** No file: the demo keeps the hand gesture on. */
    data object Missing : DemoInputRead
    /** The file is there but not a valid input file (the demo keeps the gesture on too), or `cat` failed otherwise. */
    data object Invalid : DemoInputRead
    data class Value(val pauseGesture: Boolean) : DemoInputRead
}

/** What the demos of one headset apply: [pauseGesture] when they all agree, null when [mixed]. */
data class DemoInputSummary(val pauseGesture: Boolean?, val mixed: Boolean)

/**
 * The per-headset input file of the demos with the shared pause (demo-session.md「端末ごとの入力の設定」):
 * `/sdcard/Android/data/<package>/files/hapbeat-demo-input.json`, read once when the demo starts. `pause_gesture` false:
 * the left-hand menu gesture does not open the pause (the controller's ≡ and CONTROL menu_open still do). Written over adb
 * like [DeviceAddressFile] (`mkdir -p`, write, read back). Pure Kotlin so the rules run in JVM unit tests.
 */
object DemoInputFile {
    const val FILE_NAME = "hapbeat-demo-input.json"

    fun path(packageName: String): String = "${DeviceAddressFile.dir(packageName)}/$FILE_NAME"

    /** The file content: one JSON line and a newline. */
    fun content(pauseGesture: Boolean): String = "{\"version\":1,\"pause_gesture\":$pauseGesture}\n"

    fun mkdirCommand(packageName: String): String = DeviceAddressFile.mkdirCommand(packageName)

    /** Writes [content] with printf (the JSON has no `'`, `%` or `\`, so it goes in single quotes as is). */
    fun writeCommand(packageName: String, pauseGesture: Boolean): String =
        "printf '%s\\n' '${content(pauseGesture).trimEnd('\n')}' > ${path(packageName)}"

    fun readCommand(packageName: String): String = "cat ${path(packageName)}"

    /** `cat` result ([exitCode], stdout + stderr) -> what the file holds. */
    fun parse(exitCode: Int, output: String): DemoInputRead {
        if (exitCode != 0) return if (output.contains("No such file", ignoreCase = true)) DemoInputRead.Missing else DemoInputRead.Invalid
        val json = try {
            MiniJson.parse(output.trim()) as? JsonObject
        } catch (_: JsonException) {
            null
        } ?: return DemoInputRead.Invalid
        if (json.fields.keys != setOf("version", "pause_gesture")) return DemoInputRead.Invalid
        if ((json.fields["version"] as? JsonNumber)?.longOrNull() != 1L) return DemoInputRead.Invalid
        val gesture = (json.fields["pause_gesture"] as? JsonBool)?.value ?: return DemoInputRead.Invalid
        return DemoInputRead.Value(gesture)
    }

    /** What a demo applies: a missing or invalid file keeps the gesture on. */
    fun effective(read: DemoInputRead): Boolean = when (read) {
        DemoInputRead.Missing, DemoInputRead.Invalid -> true
        is DemoInputRead.Value -> read.pauseGesture
    }

    /**
     * The installed demos that host the shared pause, in the catalog order: the files to write / read. Not the Hub (it has
     * no pause) and not MORPH (its own menu, not the shared pause), where the file would change nothing.
     */
    fun targets(installed: Set<String>): List<DemoApp> =
        DeviceAddressFile.targets(installed).filter { it.packageName != DemoCatalog.HUB_PACKAGE && it.packageName != DemoCatalog.MORPH_PACKAGE }

    /** The read-back after a write holds [written]. */
    fun verified(written: Boolean, read: DemoInputRead): Boolean = read == DemoInputRead.Value(written)

    /** [reads] (package -> read) of one headset -> the value they apply and whether they differ; null when empty. */
    fun summarize(reads: List<Pair<String, DemoInputRead>>): DemoInputSummary? {
        if (reads.isEmpty()) return null
        val values = reads.map { effective(it.second) }.distinct()
        return if (values.size == 1) DemoInputSummary(values.single(), mixed = false) else DemoInputSummary(null, mixed = true)
    }

    /** "有効" / "無効" / "混在" / "未取得" (not read). */
    fun stateText(summary: DemoInputSummary?): String = when {
        summary == null -> "未取得"
        summary.mixed -> "混在"
        summary.pauseGesture == true -> "有効"
        else -> "無効"
    }

    /** [stateText] coloured: 有効 good, 無効 an ordinary value (chosen on purpose), 混在 / 未取得 a warning. */
    fun statePart(summary: DemoInputSummary?): StatusPart = StatusPart(
        stateText(summary),
        when {
            summary == null || summary.mixed -> StatusTone.WARN
            summary.pauseGesture == true -> StatusTone.GOOD
            else -> StatusTone.VALUE
        },
    )
}
