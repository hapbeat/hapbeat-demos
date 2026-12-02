package com.hapbeat.demoremote.mirror

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CopyOnWriteArrayList

/** Decoding off the reading thread, and what a decoder that falls behind loses. */
class BackgroundVideoSinkTest {
    /** A decoder that takes [decodeMs] per packet. */
    private class SlowSink(private val decodeMs: Long) : VideoSink {
        val sizes = CopyOnWriteArrayList<Pair<Int, Int>>()
        val decoded = CopyOnWriteArrayList<ScrcpyPacket.Media>()
        @Volatile var released = 0
        override fun configure(width: Int, height: Int) { sizes.add(width to height) }
        override fun queue(packet: ScrcpyPacket.Media): Boolean {
            Thread.sleep(decodeMs)
            decoded.add(packet)
            return true
        }
        override fun drain() {}
        override fun release() { released++ }
    }

    private fun frame(n: Long, key: Boolean = false) = ScrcpyPacket.Media(false, key, n * FRAME_US, ByteArray(4))

    private fun waitUntil(what: String, timeoutMs: Long = 5_000, condition: () -> Boolean) {
        val deadline = System.nanoTime() + timeoutMs * 1_000_000
        while (!condition()) {
            if (System.nanoTime() > deadline) throw AssertionError("timed out: $what")
            Thread.sleep(5)
        }
    }

    @Test
    fun aFastDecoderGetsEveryFrameInOrder() {
        val inner = SlowSink(0)
        val sink = BackgroundVideoSink(inner)
        sink.configure(640, 480)
        sink.queue(ScrcpyPacket.Media(true, false, 0, byteArrayOf(7)))
        for (n in 1L..30L) {
            assertTrue(sink.queue(frame(n, key = n == 1L)))
            Thread.sleep(2)
        }
        waitUntil("every frame") { inner.decoded.count { !it.config } == 30 }
        assertEquals((1L..30L).map { it * FRAME_US }, inner.decoded.filter { !it.config }.map { it.ptsUs })
        assertEquals(listOf(640 to 480), inner.sizes.toList())
        assertEquals(0L, sink.droppedPackets)
        sink.release()
        assertEquals(1, inner.released)
    }

    @Test
    fun aSlowDecoderNeitherHoldsUpTheReaderNorFallsBehind() {
        // 200 ms per frame against 33 ms of video per frame: six times too slow.
        val inner = SlowSink(200)
        val sink = BackgroundVideoSink(inner)
        sink.configure(640, 480)
        sink.queue(ScrcpyPacket.Media(true, false, 0, byteArrayOf(7)))
        // Paced like the Quest's 30 fps.
        var slowest = 0L
        for (n in 1L..60L) {
            val started = System.nanoTime()
            sink.queue(frame(n, key = n % 10 == 1L))
            slowest = maxOf(slowest, System.nanoTime() - started)
            // Never more than about 100 ms of video waits.
            assertTrue("waiting: ${sink.queuedUs()} us", sink.queuedUs() <= BackgroundVideoSink.MAX_QUEUED_US)
            Thread.sleep(FRAME_US / 1_000)
        }
        assertTrue("the reader waited ${slowest / 1_000_000} ms for the decoder", slowest / 1_000_000 < 20)
        assertTrue("nothing was dropped", sink.droppedPackets > 0)
        Thread.sleep(500)
        sink.release()
        val pts = inner.decoded.filter { !it.config }
        // What was decoded after a gap always starts at a keyframe.
        pts.zipWithNext().filter { (a, b) -> b.ptsUs != a.ptsUs + FRAME_US }.forEach { (a, b) ->
            assertTrue("frame ${b.ptsUs / FRAME_US} after ${a.ptsUs / FRAME_US} is not a keyframe", b.keyFrame)
        }
        assertTrue("far fewer frames decoded than read: ${pts.size}", pts.size < 30)
    }

    @Test
    fun aNewStreamDropsWhatWaitsForTheOldOne() {
        val inner = SlowSink(100)
        val sink = BackgroundVideoSink(inner)
        sink.configure(640, 480)
        for (n in 1L..3L) sink.queue(frame(n, key = n == 1L))
        sink.configure(800, 600)
        sink.queue(frame(10, key = true))
        waitUntil("the new stream's frame") { inner.decoded.any { it.ptsUs == 10 * FRAME_US } }
        assertEquals(listOf(640 to 480, 800 to 600), inner.sizes.toList())
        assertTrue(inner.decoded.size < 4)
        sink.release()
    }

    @Test
    fun aDecoderFailureReachesTheReader() {
        val inner = object : VideoSink {
            override fun configure(width: Int, height: Int) {}
            override fun queue(packet: ScrcpyPacket.Media): Boolean = throw IllegalStateException("decoder died")
            override fun drain() {}
            override fun release() {}
        }
        val sink = BackgroundVideoSink(inner)
        sink.configure(640, 480)
        sink.queue(frame(1, key = true))
        try {
            waitUntil("the failure") {
                sink.queue(frame(2))
                false
            }
            throw AssertionError("no failure")
        } catch (e: IllegalStateException) {
            assertEquals("decoder died", e.message)
        }
        sink.release()
    }

    private companion object {
        const val FRAME_US = 33_333L
    }
}
