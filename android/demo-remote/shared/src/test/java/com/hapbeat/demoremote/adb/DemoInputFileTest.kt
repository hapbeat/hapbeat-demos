package com.hapbeat.demoremote.adb

import com.hapbeat.demoremote.DemoCatalog
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class DemoInputFileTest {
    @Test
    fun buildsContent() {
        assertEquals("{\"version\":1,\"pause_gesture\":false}\n", DemoInputFile.content(false))
        assertEquals("{\"version\":1,\"pause_gesture\":true}\n", DemoInputFile.content(true))
    }

    @Test
    fun commands() {
        val pkg = "com.hapbeat.boxing"
        assertEquals("/sdcard/Android/data/com.hapbeat.boxing/files/hapbeat-demo-input.json", DemoInputFile.path(pkg))
        assertEquals("mkdir -p /sdcard/Android/data/com.hapbeat.boxing/files", DemoInputFile.mkdirCommand(pkg))
        assertEquals(
            "printf '%s\\n' '{\"version\":1,\"pause_gesture\":false}' > /sdcard/Android/data/com.hapbeat.boxing/files/hapbeat-demo-input.json",
            DemoInputFile.writeCommand(pkg, false),
        )
        assertEquals("cat /sdcard/Android/data/com.hapbeat.boxing/files/hapbeat-demo-input.json", DemoInputFile.readCommand(pkg))
    }

    @Test
    fun parsesCat() {
        assertEquals(DemoInputRead.Value(false), DemoInputFile.parse(0, "{\"version\":1,\"pause_gesture\":false}\n"))
        assertEquals(DemoInputRead.Value(true), DemoInputFile.parse(0, "{ \"pause_gesture\": true, \"version\": 1 }\r\n"))
        assertEquals(
            DemoInputRead.Missing,
            DemoInputFile.parse(1, "cat: /sdcard/Android/data/x/files/hapbeat-demo-input.json: No such file or directory\n"),
        )
        assertEquals(DemoInputRead.Invalid, DemoInputFile.parse(1, "cat: ...: Permission denied"))
        listOf(
            "",
            "not json",
            "{\"version\":2,\"pause_gesture\":false}",
            "{\"version\":1}",
            "{\"pause_gesture\":false}",
            "{\"version\":1,\"pause_gesture\":false,\"extra\":1}",
            "{\"version\":1,\"pause_gesture\":0}",
            "{\"version\":1,\"pause_gesture\":\"false\"}",
            "{\"version\":1,\"pause_gesture\":null}",
            "{\"version\":1.5,\"pause_gesture\":false}",
            "{\"version\":1,\"pause_gesture\":false,\"pause_gesture\":true}",
            "[false]",
        ).forEach { assertEquals(it, DemoInputRead.Invalid, DemoInputFile.parse(0, it)) }
    }

    @Test
    fun missingOrInvalidKeepsTheGesture() {
        assertTrue(DemoInputFile.effective(DemoInputRead.Missing))
        assertTrue(DemoInputFile.effective(DemoInputRead.Invalid))
        assertFalse(DemoInputFile.effective(DemoInputRead.Value(false)))
    }

    @Test
    fun verifiesReadBack() {
        assertTrue(DemoInputFile.verified(false, DemoInputRead.Value(false)))
        assertFalse(DemoInputFile.verified(false, DemoInputRead.Value(true)))
        assertFalse(DemoInputFile.verified(true, DemoInputRead.Missing))
        assertFalse(DemoInputFile.verified(false, DemoInputRead.Invalid))
    }

    @Test
    fun targetsLeaveOutTheHubAndMorph() {
        val installed = setOf(DemoCatalog.HUB_PACKAGE, DemoCatalog.MORPH_PACKAGE, "com.hapbeat.boxing", "jp.hapbeat.volley", "com.other.app")
        assertEquals(listOf("jp.hapbeat.volley", "com.hapbeat.boxing"), DemoInputFile.targets(installed).map { it.packageName })
        assertTrue(DemoInputFile.targets(setOf(DemoCatalog.HUB_PACKAGE, DemoCatalog.MORPH_PACKAGE)).isEmpty())
        // Every other demo of the catalog hosts the shared pause.
        val all = DemoCatalog.apps.map { it.packageName }.toSet()
        assertEquals(7, DemoInputFile.targets(all).size)
    }

    @Test
    fun summarizes() {
        assertNull(DemoInputFile.summarize(emptyList()))
        val off = DemoInputRead.Value(false)
        assertEquals(DemoInputSummary(false, mixed = false), DemoInputFile.summarize(listOf("a" to off, "b" to off)))
        // A missing file is the same as true.
        assertEquals(
            DemoInputSummary(true, mixed = false),
            DemoInputFile.summarize(listOf("a" to DemoInputRead.Missing, "b" to DemoInputRead.Value(true))),
        )
        assertEquals(DemoInputSummary(null, mixed = true), DemoInputFile.summarize(listOf("a" to off, "b" to DemoInputRead.Missing)))
    }

    @Test
    fun texts() {
        assertEquals("未取得", DemoInputFile.stateText(null))
        assertEquals("有効", DemoInputFile.stateText(DemoInputSummary(true, false)))
        assertEquals("無効", DemoInputFile.stateText(DemoInputSummary(false, false)))
        assertEquals("混在", DemoInputFile.stateText(DemoInputSummary(null, true)))
    }
}
