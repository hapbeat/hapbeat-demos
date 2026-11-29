package com.hapbeat.demoremote.data

import com.hapbeat.demoremote.DemoCatalog
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class QrImportTest {
    private val five = listOf("energy-duel", "volley", "boxing", "fps", "handdemo").map { PresetStep(it) }

    @Test
    fun playsTheFirstNInThePlaylistOrder() {
        assertEquals(4, QrImport.DEFAULT_PLAY_COUNT)
        assertEquals(listOf(3, 4, QrImport.ALL), QrImport.PLAY_COUNTS)
        assertEquals(five.take(3), QrImport.playedSteps(five, 3))
        assertEquals(five.take(4), QrImport.playedSteps(five, 4))
        assertEquals(five, QrImport.playedSteps(five, QrImport.ALL))
        // A playlist no longer than the count plays all of it.
        assertEquals(five.take(2), QrImport.playedSteps(five.take(2), 4))
        assertEquals(2, QrImport.playedCount(five.take(2), 3))
        assertEquals(5, QrImport.playedCount(five, QrImport.ALL))
        assertTrue(QrImport.isPlayCount(QrImport.ALL))
        assertFalse(QrImport.isPlayCount(5))
        assertEquals("すべて", QrImport.playCountText(QrImport.ALL))
        assertEquals("3", QrImport.playCountText(3))
    }

    @Test
    fun keepsTheWholeImportAndChecksItAgain() {
        val presets = listOf(RemotePreset("来場者 A", five), RemotePreset("B", listOf(PresetStep("volley", mapOf("scene" to "match")))))
        val read = QrImport.decode(QrImport.encode(presets))
        assertEquals(presets, read?.presets)
        assertNull(QrImport.decode(""))
        assertNull(QrImport.decode("{"))
        assertNull(QrImport.decode("""{"version":2,"presets":[]}"""))
        assertNull(QrImport.decode("""{"version":1,"presets":[]}"""))
        // A demo this app no longer knows drops the slot (nothing is started half-checked).
        assertNull(QrImport.decode(QrImport.encode(listOf(RemotePreset("x", listOf(PresetStep("unknown-demo")))))))
    }

    @Test
    fun planCommandCarriesTheStepsAsTheHubStartExtra() {
        val steps = listOf(PresetStep("boxing", mapOf("tutorial" to "off")), PresetStep("fps", retry = true), PresetStep("volley"))
        assertEquals(
            "am start -n jp.hapbeat.demohub/com.unity3d.player.UnityPlayerGameActivity --es com.hapbeat.demo_hub.start " +
                "'{\"version\":1,\"steps\":[{\"demo_id\":\"boxing\",\"options\":{\"tutorial\":\"off\"}},{\"demo_id\":\"fps\",\"retry\":true},{\"demo_id\":\"volley\"}]}'",
            DemoCatalog.hubPlanCommand(steps),
        )
    }

    @Test
    fun boxingAndFpsOfferNoTutorialLikeEnergyDuel() {
        val duel = DemoCatalog.optionsFor(DemoCatalog.ENERGY_DUEL_ID).first { it.id == "tutorial" }
        listOf("boxing", "fps").forEach { demo ->
            val tutorial = DemoCatalog.optionsFor(demo).first { it.id == "tutorial" }
            assertEquals(duel, tutorial)
            assertEquals(mapOf("tutorial" to "off"), DemoCatalog.applicableOptions(demo, mapOf("tutorial" to "off")))
        }
        val aim = DemoCatalog.optionsFor(DemoCatalog.ENERGY_DUEL_ID).first { it.id == "aim_assist" }
        assertEquals("on", aim.default)
        assertEquals(listOf("on", "off"), aim.values.map { it.value })
    }
}
