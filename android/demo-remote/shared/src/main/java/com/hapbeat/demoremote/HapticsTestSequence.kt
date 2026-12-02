package com.hapbeat.demoremote

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** One position of the 触覚テスト: the CONTROL `haptics_test` `scene_id` and what the screen shows while it plays. */
data class HapticsTestStep(val position: String, val label: String)

/**
 * The 触覚テスト as staff use it to find devices worn on the wrong side: one CONTROL `haptics_test` per position, neck, right
 * wrist, left wrist, each after the previous tone (0.6 s on the Hub) and a short gap, about 2.4 s in all
 * (contracts demo-switch-control.md). [send] sends one step; [onStep] gets the step that plays, null once the last tone has
 * ended. A press while it runs starts it again from the neck. [wait] is replaceable so that tests run without time.
 */
class HapticsTestSequence(
    private val scope: CoroutineScope,
    private val send: (HapticsTestStep) -> Unit,
    private val onStep: (HapticsTestStep?) -> Unit,
    private val wait: suspend (Long) -> Unit = { delay(it) },
) {
    private var job: Job? = null

    val running: Boolean get() = job?.isActive == true

    fun start() {
        job?.cancel()
        // Lazy, so that [job] already names this run when its body (and its finally) first runs.
        val own = scope.launch(start = CoroutineStart.LAZY) {
            try {
                STEPS.forEachIndexed { index, step ->
                    onStep(step)
                    send(step)
                    wait(TONE_MS)
                    if (index < STEPS.lastIndex) wait(GAP_MS)
                }
            } finally {
                // A restart has already shown its own first step: only the run still current clears the line.
                if (job === coroutineContext[Job]) onStep(null)
            }
        }
        job = own
        own.start()
    }

    /** Ends a run without sending more (the screen goes away, another HMD is chosen). */
    fun cancel() {
        val current = job ?: return
        job = null
        current.cancel()
        onStep(null)
    }

    companion object {
        /** The Hub's tone for one position (contracts: 0.6 s). */
        const val TONE_MS = 600L
        const val GAP_MS = 300L

        val STEPS = listOf(
            HapticsTestStep("neck", "首"),
            HapticsTestStep("right_wrist", "右手"),
            HapticsTestStep("left_wrist", "左手"),
        )
    }
}
