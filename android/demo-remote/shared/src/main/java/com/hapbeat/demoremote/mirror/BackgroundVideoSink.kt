package com.hapbeat.demoremote.mirror

/**
 * Decodes on its own thread, so that the thread reading the Quest's stream (which also relays it to phones) never waits for
 * the decoder. A decoder that falls behind loses frames instead of letting them pile up: when the packets waiting for it
 * span more than [maxQueuedUs] of video, they are dropped and decoding starts again at the next keyframe (as
 * [VideoSink.queue] returning false does on a phone). Without this, a slow decoder backs up the TCP stream from the Quest, and
 * the picture (the PC's and the phones') falls further and further behind.
 *
 * [inner] is only touched by the decoding thread, and by [release] once that thread has ended.
 */
class BackgroundVideoSink(
    private val inner: VideoSink,
    private val maxQueuedUs: Long = MAX_QUEUED_US,
) : VideoSink {
    private sealed interface Work {
        class Configure(val width: Int, val height: Int) : Work
        class Decode(val packet: ScrcpyPacket.Media) : Work
    }

    private val lock = Object()
    private val queue = ArrayDeque<Work>()
    private var waitingForKeyFrame = false
    private var stopping = false
    private var thread: Thread? = null
    @Volatile private var failure: Exception? = null

    /** Media packets dropped because the decoder fell behind (counted for the self-test). */
    @Volatile var droppedPackets = 0L
        private set

    override fun configure(width: Int, height: Int) {
        throwFailure()
        synchronized(lock) {
            // What is still waiting belongs to the previous stream.
            dropPackets(all = true)
            waitingForKeyFrame = false
            queue.addLast(Work.Configure(width, height))
            if (thread == null) thread = Thread(::decodeLoop, "mirror-decode").apply { isDaemon = true; start() }
            lock.notifyAll()
        }
    }

    /** Never waits for the decoder; true, as the reader has nothing to do about a frame dropped here. */
    override fun queue(packet: ScrcpyPacket.Media): Boolean {
        throwFailure()
        synchronized(lock) {
            if (thread == null) return true // no session yet: nothing to decode into
            if (!packet.config) {
                if (waitingForKeyFrame && !packet.keyFrame) {
                    droppedPackets++
                    return true
                }
                val oldest = queue.firstOrNull { it is Work.Decode && !it.packet.config } as Work.Decode?
                if (oldest != null && packet.ptsUs - oldest.packet.ptsUs > maxQueuedUs) {
                    dropPackets(all = false)
                    if (!packet.keyFrame) {
                        waitingForKeyFrame = true
                        droppedPackets++
                        return true
                    }
                }
                if (packet.keyFrame) waitingForKeyFrame = false
            }
            queue.addLast(Work.Decode(packet))
            lock.notifyAll()
        }
        return true
    }

    /** The decoding thread outputs each frame as soon as it is decoded. */
    override fun drain() = Unit

    override fun release() {
        val running = synchronized(lock) {
            stopping = true
            queue.clear()
            lock.notifyAll()
            thread.also { thread = null }
        }
        running?.join()
        inner.release()
        synchronized(lock) {
            stopping = false
            waitingForKeyFrame = false
        }
        failure = null
    }

    /** Video waiting for the decoder, in µs of presentation time (0 when at most one frame waits). */
    fun queuedUs(): Long = synchronized(lock) {
        val frames = queue.mapNotNull { (it as? Work.Decode)?.packet?.takeUnless { p -> p.config } }
        if (frames.size < 2) 0L else frames.last().ptsUs - frames.first().ptsUs
    }

    /** Drops the frames waiting (all: config packets too); a config packet belongs to the stream that follows it. */
    private fun dropPackets(all: Boolean) {
        val before = queue.size
        queue.removeAll { it is Work.Decode && (all || !it.packet.config) }
        droppedPackets += before - queue.size
    }

    private fun throwFailure() {
        failure?.let { throw it }
    }

    private fun decodeLoop() {
        while (true) {
            val work = synchronized(lock) {
                while (queue.isEmpty() && !stopping) lock.wait()
                if (stopping) return
                queue.removeFirst()
            }
            try {
                when (work) {
                    is Work.Configure -> inner.configure(work.width, work.height)
                    is Work.Decode -> {
                        if (!inner.queue(work.packet)) {
                            // A decoder that refuses a packet has lost the frames that follow: start again at a keyframe.
                            synchronized(lock) {
                                dropPackets(all = false)
                                waitingForKeyFrame = true
                            }
                        }
                        inner.drain()
                    }
                }
            } catch (e: Exception) {
                // Given to the reading thread with its next packet: the session ends as if the decoder had failed there.
                failure = e
                return
            }
        }
    }

    companion object {
        /** About three frames at 30 fps. */
        const val MAX_QUEUED_US = 100_000L
    }
}
