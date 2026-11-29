package com.hapbeat.demoremote

import com.hapbeat.demoremote.protocol.DemoSwitchProtocol

/**
 * How one piece of a status line is drawn: [PLAIN] for the words around the values (the theme's text colour, normal
 * weight); the values in bold with a colour by meaning: [VALUE] an ordinary value (the theme's primary colour), [GOOD]
 * connected / on / FIRE, [WARN] not read, mixed, no answer, [BAD] an error. The text always says the same as the colour.
 */
enum class StatusTone { PLAIN, VALUE, GOOD, WARN, BAD }

data class StatusPart(val text: String, val tone: StatusTone)

/** The tone rules of the status tab and the selected HMD's status area. Pure Kotlin so they run in JVM unit tests. */
object StatusParts {
    fun plain(text: String) = StatusPart(text, StatusTone.PLAIN)

    fun value(text: String) = StatusPart(text, StatusTone.VALUE)

    /** "○" connected / answered, "×" not, "-" not probed yet. */
    fun mark(value: Boolean?): StatusPart = when (value) {
        true -> StatusPart("○", StatusTone.GOOD)
        false -> StatusPart("×", StatusTone.WARN)
        null -> StatusPart("-", StatusTone.WARN)
    }

    /** "85%", red at 20% or less, "--%" not read. */
    fun battery(level: Int?): StatusPart = when {
        level == null -> StatusPart("--%", StatusTone.WARN)
        level <= 20 -> StatusPart("$level%", StatusTone.BAD)
        else -> StatusPart("$level%", StatusTone.VALUE)
    }

    /** ON is good, OFF needs attention (no haptics). */
    fun onOff(value: Boolean): StatusPart = if (value) StatusPart("ON", StatusTone.GOOD) else StatusPart("OFF", StatusTone.WARN)

    /** A value whose text says it is not known ("未取得", "混在", "-", "--"...): [StatusTone.WARN], else [StatusTone.VALUE]. */
    fun known(text: String, known: Boolean): StatusPart = StatusPart(text, if (known) StatusTone.VALUE else StatusTone.WARN)

    /** The haptics delivery value: FIRE good, stream an ordinary value, MORPH's "off" and anything not read / unsupported a warning. */
    fun delivery(value: String?): StatusTone = when (value) {
        DemoSwitchProtocol.HAPTICS_DELIVERY_FIRE -> StatusTone.GOOD
        DemoSwitchProtocol.HAPTICS_DELIVERY_STREAM -> StatusTone.VALUE
        else -> StatusTone.WARN
    }
}
