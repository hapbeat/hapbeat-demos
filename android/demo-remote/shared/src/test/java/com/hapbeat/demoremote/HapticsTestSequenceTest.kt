package com.hapbeat.demoremote

import com.hapbeat.demoremote.protocol.AuthConfig
import com.hapbeat.demoremote.protocol.DemoSwitchMessage
import com.hapbeat.demoremote.protocol.DemoSwitchProtocol
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.yield
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The 触覚テスト's order, timing and positions. Nothing is sent: the send is replaced by a list. */
class HapticsTestSequenceTest {
    private class Recorder(scope: CoroutineScope) {
        val sent = mutableListOf<String>()
        val shown = mutableListOf<String?>()
        val waits = mutableListOf<Long>()
        private val gate = Channel<Unit>(Channel.UNLIMITED)
        val sequence = HapticsTestSequence(
            scope,
            send = { sent += it.position },
            onStep = { shown += it?.label },
            wait = { waits += it; gate.receive() },
        )

        /** Presses the button and lets the run reach its first wait. */
        suspend fun press() {
            sequence.start()
            repeat(10) { yield() }
        }

        /** Lets [count] waits end, then lets the run go on to its next wait. */
        suspend fun pass(count: Int = 1) {
            repeat(count) { gate.send(Unit) }
            repeat(10) { yield() }
        }
    }

    @Test
    fun neckThenRightThenLeftWithTheToneAndGap() = runBlocking(Dispatchers.Unconfined) {
        val r = Recorder(this)
        r.press()
        assertEquals(listOf("neck"), r.sent)
        assertEquals(listOf<String?>("首"), r.shown)
        assertTrue(r.sequence.running)
        r.pass(2)
        assertEquals(listOf("neck", "right_wrist"), r.sent)
        r.pass(2)
        assertEquals(listOf("neck", "right_wrist", "left_wrist"), r.sent)
        r.pass(1)
        // 0.6 s tone and 0.3 s gap each, no gap after the last: 2.4 s in all.
        assertEquals(listOf(600L, 300L, 600L, 300L, 600L), r.waits)
        assertEquals(2_400L, r.waits.sum())
        assertEquals(listOf<String?>("首", "右手", "左手", null), r.shown)
        assertFalse(r.sequence.running)
    }

    @Test
    fun aPressWhileItPlaysStartsAgainFromTheNeck() = runBlocking(Dispatchers.Unconfined) {
        val r = Recorder(this)
        r.press()
        r.pass(2)
        assertEquals(listOf("neck", "right_wrist"), r.sent)
        r.press()
        assertEquals(listOf("neck", "right_wrist", "neck"), r.sent)
        // The first run's end does not blank the restarted one.
        assertEquals("首", r.shown.last())
        r.pass(5)
        assertEquals(listOf("neck", "right_wrist", "neck", "right_wrist", "left_wrist"), r.sent)
        assertNull(r.shown.last())
        assertFalse(r.sequence.running)
    }

    @Test
    fun cancelStopsWithoutSendingMore() = runBlocking(Dispatchers.Unconfined) {
        val r = Recorder(this)
        r.press()
        r.sequence.cancel()
        r.pass(5)
        assertEquals(listOf("neck"), r.sent)
        assertNull(r.shown.last())
    }

    @Test
    fun eachStepIsAPositionalHapticsTestToTheHub() {
        val controls = HapticsTestSequence.STEPS.map(ControlCatalog::hubHapticsTestAt)
        assertEquals(listOf("neck", "right_wrist", "left_wrist"), controls.map { it.sceneId })
        assertTrue(controls.all { it.action == "haptics_test" && it.demoId == DemoCatalog.HUB_ID })
        val config = AuthConfig(secret = null, allowUnsigned = true)
        controls.forEach { control ->
            val json = DemoSwitchProtocol.buildControl("remote-pixel", 7, DemoCatalog.HUB_ID, control.action, control.sceneId, config)
            val parsed = DemoSwitchProtocol.parse(json.toByteArray()) as DemoSwitchMessage.Control
            assertEquals(control.sceneId, parsed.sceneId)
        }
        // A position is only for haptics_test, and only the three of the contract.
        val bad = DemoSwitchProtocol.buildControl("remote-pixel", 8, DemoCatalog.HUB_ID, "haptics_test", "pos_neck", config)
        assertNull(DemoSwitchProtocol.parse(bad.toByteArray()))
        val other = DemoSwitchProtocol.buildControl("remote-pixel", 9, DemoCatalog.HUB_ID, "haptics_on", "neck", config)
        assertNull(DemoSwitchProtocol.parse(other.toByteArray()))
    }
}
