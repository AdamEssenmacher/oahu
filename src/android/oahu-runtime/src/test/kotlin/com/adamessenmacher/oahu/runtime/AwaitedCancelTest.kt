package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import kotlin.concurrent.thread
import kotlin.coroutines.CoroutineContext
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Cancelling the coroutine that waits for a call made with `callAwaited`: what reaches the port's `cancel`, when, and
 * how long the call goes on waiting. Each call runs in a coroutine of its own on an unconfined dispatcher, which
 * resumes a cancelled call inline inside its cancel; the connection posts its cancels and resumes to the test's own
 * dispatcher, which runs them only when the test lets it.
 */
@OptIn(ExperimentalCoroutinesApi::class)
class AwaitedCancelTest {
    private val port = TestPort()
    private val connection = OahuConnection(port)
    private val log = mutableListOf<String>()

    private fun TestScope.start(member: Int, cancelFirst: Boolean = false): Job =
        CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
            if (cancelFirst) currentCoroutineContext().cancel()
            try {
                connection.callAwaited(member)
                log += "returned $member"
            } catch (cancelled: CancellationException) {
                log += "cancelled $member"
                throw cancelled
            }
        }

    private fun TestScope.posting() {
        connection.resumeDispatcher = StandardTestDispatcher(testScheduler)
    }

    /** A dispatcher a call that never waits must not touch. */
    private object Untouched : CoroutineDispatcher() {
        override fun dispatch(context: CoroutineContext, block: Runnable) = error("A call that did not wait posted.")
    }

    @Test
    fun cancellingTheCoroutineAsksThePortOnceInALaterTurnAndTheCallGoesOnWaiting() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        val job = start(1)
        job.cancel()
        // Never inside the cancel, even on the owner thread.
        assertTrue(port.cancels.isEmpty())
        runCurrent()
        assertEquals(listOf(1L), port.cancels)
        // The call goes on waiting: the coroutine has not ended.
        assertTrue(log.isEmpty())
        assertFalse(job.isCompleted)
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("cancelled 1"), log)
        assertTrue(job.isCancelled && job.isCompleted)
        assertEquals(listOf(1L), port.cancels)
        assertTrue(port.faults.isEmpty())
    }

    // The member runs and the port answers before the cancel is posted, so the posted turn finds the call waiting.
    @Test
    fun aCoroutineCancelledBeforeItCallsRunsTheMemberAndThenCancelsItOnce() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(5, cancelFirst = true)
        assertEquals(listOf(5 to 1L), port.awaited)
        assertTrue(port.cancels.isEmpty())
        runCurrent()
        assertEquals(listOf(1L), port.cancels)
        assertTrue(log.isEmpty())
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("cancelled 5"), log)
        assertEquals(listOf(1L), port.cancels)
    }

    /** A call that did not wait has nothing to cancel, whether it was cancelled before it called or after it returned. */
    @Test
    fun aCallThatDidNotWaitHasNothingToCancel() {
        for (case in listOf("answered true", "closed", "faulted", "writer threw")) {
            for (cancelFirst in listOf(false, true)) {
                runTest {
                    val port = TestPort()
                    val connection = OahuConnection(port)
                    connection.resumeDispatcher = Untouched
                    port.onRunAwaited = { _, _, _ -> true }
                    when (case) {
                        "closed" -> connection.close()
                        "faulted" -> port.send(7)
                    }
                    val job = CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
                        if (cancelFirst) currentCoroutineContext().cancel()
                        runCatching { connection.callAwaited(1) { if (case == "writer threw") error("refused") } }
                    }
                    job.cancel()
                    runCurrent()
                    assertTrue("$case $cancelFirst", job.isCompleted)
                    assertTrue("$case $cancelFirst", port.cancels.isEmpty())
                }
            }
        }
    }

    // The cancel is posted; by the time its turn runs the call has ended, so nothing is sent.
    @Test
    fun aCancelWhoseCallEndedBeforeItsTurnSendsNothing() {
        for (case in listOf("completed", "closed", "faulted")) {
            runTest {
                val port = TestPort()
                val connection = OahuConnection(port)
                connection.resumeDispatcher = StandardTestDispatcher(testScheduler)
                port.onRunAwaited = { _, _, _ -> false }
                var ended = false
                val job = CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
                    try {
                        connection.callAwaited(1)
                    } finally {
                        ended = true
                    }
                }
                job.cancel()
                when (case) {
                    "completed" -> port.sink.complete(1)
                    "closed" -> connection.close()
                    "faulted" -> port.send(7)
                }
                runCurrent()
                assertTrue(case, ended && job.isCancelled)
                assertTrue(case, port.cancels.isEmpty())
                assertEquals(case, if (case == "faulted") 1 else 0, port.faults.size)
            }
        }
    }

    // A close can run inside the cancel's turn, from the port's own cancel, and the call then returns once.
    @Test
    fun thePortMayDeliverCompleteOrCloseInsideTheCancel() {
        for (case in listOf("delivers", "completes", "delivers then completes", "closes")) {
            runTest {
                val port = TestPort()
                val connection = OahuConnection(port)
                connection.resumeDispatcher = StandardTestDispatcher(testScheduler)
                val seen = mutableListOf<Int>()
                port.replay = { stream -> port.send(stream) { it.writeInt(0) } }
                connection.subscribe(0, OahuReader::readInt) { seen += it }
                port.onRunAwaited = { _, _, _ -> false }
                port.onCancel = { call ->
                    if (case.startsWith("delivers")) port.send(0) { it.writeInt(9) }
                    if (case.endsWith("completes")) port.sink.complete(call)
                    if (case == "closes") connection.close()
                }
                var returned = 0
                val job = CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
                    try {
                        connection.callAwaited(1)
                    } finally {
                        returned++
                    }
                }
                job.cancel()
                runCurrent()
                assertEquals(case, listOf(1L), port.cancels)
                if (case == "delivers") {
                    assertEquals(case, 0, returned)
                    port.sink.complete(1)
                    runCurrent()
                }
                assertEquals(case, 1, returned)
                assertEquals(case, if (case.startsWith("delivers")) listOf(0, 9) else listOf(0), seen)
                assertTrue(case, port.faults.isEmpty())
            }
        }
    }

    @Test
    fun onlyTheCancelledCallsIdIsSent() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        val second = start(2)
        start(3)
        second.cancel()
        runCurrent()
        assertEquals(listOf(2L), port.cancels)
        port.sink.complete(3)
        port.sink.complete(2)
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("returned 3", "cancelled 2", "returned 1"), log)
    }

    // The posted turn has no caller to hand the failure to, so it is the connection's fault, and the waits end.
    @Test
    fun aPortWhoseCancelThrowsIsAFaultAndTheWaitingCallsReturn() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        port.onCancel = { throw IllegalStateException("refused") }
        val first = start(1)
        start(2)
        first.cancel()
        runCurrent()
        assertEquals(listOf(1L), port.cancels)
        assertEquals(listOf("Call 1 failed during cancel: java.lang.IllegalStateException"), port.faults)
        assertEquals(listOf("cancelled 1", "returned 2"), log)
        assertTrue(connection.isClosed)
    }

    @Test
    fun aCancelOffTheOwnerThreadArrivesOnTheOwnerThreadOnce() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        val job = start(1)
        thread { job.cancel() }.join()
        assertTrue(port.cancels.isEmpty())
        runCurrent()
        assertEquals(listOf(1L), port.cancels)
        assertTrue(port.cancelThreads.single() === Thread.currentThread())
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("cancelled 1"), log)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun cancellingTwiceOrAfterTheCallReturnedSendsNothingMore() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        val job = start(1)
        job.cancel()
        job.cancel()
        runCurrent()
        job.cancel()
        runCurrent()
        assertEquals(listOf(1L), port.cancels)
        port.sink.complete(1)
        runCurrent()
        job.cancel()
        runCurrent()
        assertEquals(listOf(1L), port.cancels)
        assertEquals(listOf("cancelled 1"), log)
    }

    @Test
    fun aPreviewPortsCallFromACancelledCoroutineRunsAndIsNeverWaitingToBeCancelled() = runTest {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        screen.resumeDispatcher = Untouched
        var ran = 0
        preview.onMethod(1) { { ran++ } }
        val job = CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
            currentCoroutineContext().cancel()
            screen.callAwaited(1)
            log += "returned"
        }
        runCurrent()
        assertEquals(1, ran)
        assertEquals(listOf("returned"), log)
        assertTrue(job.isCancelled)
        // The preview ignores a cancel.
        preview.cancel(1)
        screen.close()
    }

    @Test
    fun aPreviewPortIgnoresACancel() {
        val preview = OahuPreviewPort()
        OahuConnection(preview)
        preview.cancel(1)
        preview.runAwaited(0, 2, ByteBuffer.allocate(0))
        assertEquals(1, preview.calls.size)
    }
}
