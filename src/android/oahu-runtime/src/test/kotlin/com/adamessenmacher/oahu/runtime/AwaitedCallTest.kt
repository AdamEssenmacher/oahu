package com.adamessenmacher.oahu.runtime

import java.nio.ByteBuffer
import kotlin.concurrent.thread
import kotlin.coroutines.CoroutineContext
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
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
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * `callAwaited`: when a call returns, by which id, and what ends its wait. Each call runs in a coroutine of its own,
 * started at once on an unconfined dispatcher, so a resume made inside the call that let it go would show at once;
 * the connection posts its resumes to the test's own dispatcher, which runs them only when the test lets it.
 */
@OptIn(ExperimentalCoroutinesApi::class)
class AwaitedCallTest {
    private val port = TestPort()
    private val connection = OahuConnection(port)
    private val log = mutableListOf<String>()

    /** Runs [member] awaited, with the member's number as its int argument, in a coroutine that logs when it returns. */
    private fun TestScope.start(member: Int): Job =
        CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
            try {
                connection.callAwaited(member) { it.writeInt(member) }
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
    fun aCallThePortAnswersTrueForReturnsWithoutACompletion() = runTest {
        connection.resumeDispatcher = Untouched
        port.onRunAwaited = { _, _, argument ->
            log += "ran ${OahuReader(argument).readInt()}"
            true
        }
        start(3)
        assertEquals(listOf("ran 3", "returned 3"), log)
        assertEquals(listOf(3 to 1L), port.awaited)
        // Nothing is left waiting, so a completion for the call is a broken seam.
        port.sink.complete(1)
        assertEquals("Call 1 completed, but no call with that id is waiting.", port.faults.single())
    }

    // A call the port answers at once does not suspend, whatever the dispatcher: the code after it runs inside the
    // coroutine's first turn, before a task queued earlier.
    @Test
    fun aCallThePortAnswersTrueForReturnsWithoutSuspending() = runTest {
        connection.resumeDispatcher = Untouched
        port.onRunAwaited = { _, _, _ -> true }
        val queued = StandardTestDispatcher(testScheduler)
        CoroutineScope(queued).launch { log += "queued earlier" }
        CoroutineScope(queued).launch(start = CoroutineStart.UNDISPATCHED) {
            connection.callAwaited(1)
            log += "returned 1"
        }
        assertEquals(listOf("returned 1"), log)
        runCurrent()
        assertEquals(listOf("returned 1", "queued earlier"), log)
    }

    @Test
    fun aCallThePortAnswersFalseForWaitsForItsOwnCompletion() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        runCurrent()
        assertTrue(log.isEmpty())
        port.sink.complete(1)
        // The code after the call runs in a later turn, not inside the completion.
        assertTrue(log.isEmpty())
        runCurrent()
        assertEquals(listOf("returned 1"), log)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun whatArrivedBeforeTheCompletionIsThereWhenTheCallReturns() = runTest {
        posting()
        port.replay = { stream -> port.send(stream) { it.writeInt(0) } }
        connection.subscribe(0, OahuReader::readInt) { log += "apply $it" }
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        port.send(0) { it.writeInt(5) }
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("apply 0", "apply 5", "returned 1"), log)
    }

    @Test
    fun idsCountFromOneAndAreNeverReused() = runTest {
        posting()
        // Calls 2 and 4 complete at once; 1 and 3 wait.
        port.onRunAwaited = { _, call, _ -> call % 2 == 0L }
        repeat(4) { start(it) }
        assertEquals(listOf(0 to 1L, 1 to 2L, 2 to 3L, 3 to 4L), port.awaited)
        port.sink.complete(3)
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("returned 1", "returned 3", "returned 2", "returned 0"), log)
        // Nothing waits now, and the next call still takes a new id.
        start(9)
        assertEquals(9 to 5L, port.awaited.last())
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun closeReturnsEveryWaitingCallOnceAndALaterCompletionIsIgnored() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        start(2)
        connection.close()
        // Never inside the close.
        assertTrue(log.isEmpty())
        runCurrent()
        assertEquals(listOf("returned 1", "returned 2"), log)
        // Late, as a message to a closed screen is.
        port.sink.complete(1)
        port.sink.complete(2)
        runCurrent()
        assertEquals(listOf("returned 1", "returned 2"), log)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aCallAfterCloseReturnsAtOnceAndDoesNotReachThePort() = runTest {
        connection.resumeDispatcher = Untouched
        connection.close()
        start(1)
        assertEquals(listOf("returned 1"), log)
        assertTrue(port.awaited.isEmpty())
    }

    @Test
    fun aWriterThatThrowsLeavesTheCallBeforeThePort() = runTest {
        connection.resumeDispatcher = Untouched
        val refused = IllegalStateException("refused")
        val thrown = runCatching { connection.callAwaited(1) { throw refused } }.exceptionOrNull()
        assertTrue(thrown === refused)
        assertTrue(port.awaited.isEmpty())
        // The id was not taken.
        port.onRunAwaited = { _, _, _ -> true }
        connection.callAwaited(2)
        assertEquals(listOf(2 to 1L), port.awaited)
    }

    @Test
    fun aWriterThatClosesTheScreenSendsNothingAndTheCallReturns() = runTest {
        connection.resumeDispatcher = Untouched
        connection.callAwaited(1) {
            connection.close()
            it.writeInt(1)
        }
        assertTrue(port.awaited.isEmpty())
        assertTrue(connection.isClosed)
    }

    @Test
    fun aSecondCompletionOfOneCallIsAFault() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        port.sink.complete(1)
        port.sink.complete(1)
        assertEquals("Call 1 completed, but no call with that id is waiting.", port.faults.single())
        runCurrent()
        assertEquals(listOf("returned 1"), log)
    }

    @Test
    fun aCompletionOffTheOwnerThreadIsAFaultThereAndTheWaitingCallReturns() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        var faultThread: Thread? = null
        port.onFault = { faultThread = Thread.currentThread() }
        val other = thread { port.sink.complete(1) }
        other.join()
        assertEquals("Call 1 completed off the connection's UI thread.", port.faults.single())
        assertTrue(faultThread === other)
        assertTrue(log.isEmpty())
        runCurrent()
        assertEquals(listOf("returned 1"), log)
    }

    @Test
    fun aCompletionOffTheOwnerThreadAfterCloseIsIgnored() = runTest {
        connection.close()
        thread { port.sink.complete(1) }.join()
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aCallOffTheOwnerThreadIsAFaultAndRunsNothing() = runTest {
        var failure: Throwable? = null
        thread {
            failure = runCatching { kotlinx.coroutines.runBlocking { connection.callAwaited(1) } }.exceptionOrNull()
        }.join()
        assertTrue(failure is IllegalStateException)
        assertEquals("Use the connection on its UI thread.", port.faults.single())
        assertTrue(port.awaited.isEmpty())
    }

    @Test
    fun aFaultWhoseReportReturnsReturnsTheWaitingCalls() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        start(1)
        start(2)
        // A message for a stream that is not open is a fault.
        port.send(7)
        assertTrue(log.isEmpty())
        runCurrent()
        assertEquals(listOf("returned 1", "returned 2"), log)
        // The connection is latched: a later completion and a later call do nothing.
        port.sink.complete(1)
        start(3)
        runCurrent()
        assertEquals(1, port.faults.size)
        assertEquals(listOf(1 to 1L, 2 to 2L), port.awaited)
        assertEquals(listOf("returned 1", "returned 2", "returned 3"), log)
    }

    /** The port may complete the call, close the screen or fault inside the call that runs it; the call returns once. */
    @Test
    fun thePortMayEndTheCallInsideTheCallThatRunsIt() {
        for (case in listOf("complete then false", "complete then true", "close", "fault")) {
            runTest {
                val port = TestPort()
                val connection = OahuConnection(port)
                connection.resumeDispatcher = Untouched
                port.onRunAwaited = { _, call, _ ->
                    when (case) {
                        "close" -> connection.close()
                        "fault" -> port.send(7)
                        else -> port.sink.complete(call)
                    }
                    case == "complete then true"
                }
                var returned = 0
                CoroutineScope(StandardTestDispatcher(testScheduler)).launch(start = CoroutineStart.UNDISPATCHED) {
                    connection.callAwaited(1)
                    returned++
                }
                assertEquals(case, 1, returned)
                runCurrent()
                assertEquals(case, 1, returned)
                assertEquals(case, if (case == "fault") 1 else 0, port.faults.size)
            }
        }
    }

    @Test
    fun aPortThatThrowsLeavesNothingWaitingAndTheIdStaysUsed() = runTest {
        connection.resumeDispatcher = Untouched
        val refused = IllegalStateException("refused")
        port.onRunAwaited = { _, _, _ -> throw refused }
        repeat(2) {
            val thrown = runCatching { connection.callAwaited(1) }.exceptionOrNull()
            assertTrue(thrown === refused)
        }
        assertEquals(listOf(1 to 1L, 1 to 2L), port.awaited)
        // Neither call is waiting, so a completion for either is a broken seam.
        port.sink.complete(1)
        assertEquals("Call 1 completed, but no call with that id is waiting.", port.faults.single())
    }

    @Test
    fun aPortThatThrowsLeavesTheNextIdForTheNextCall() = runTest {
        connection.resumeDispatcher = Untouched
        port.onRunAwaited = { _, call, _ -> if (call == 1L) error("refused") else true }
        assertTrue(runCatching { connection.callAwaited(1) }.exceptionOrNull() is IllegalStateException)
        connection.callAwaited(2)
        assertEquals(listOf(1 to 1L, 2 to 2L), port.awaited)
        port.sink.complete(2)
        assertEquals("Call 2 completed, but no call with that id is waiting.", port.faults.single())
    }

    /** A close or a fault inside a port call that then throws has already let the call go; the exception goes on. */
    @Test
    fun aPortThatClosesOrFaultsAndThenThrowsLetsTheExceptionGoOn() {
        for (case in listOf("close", "fault")) {
            runTest {
                val port = TestPort()
                val connection = OahuConnection(port)
                connection.resumeDispatcher = Untouched
                val refused = IllegalStateException("refused")
                port.onRunAwaited = { _, _, _ ->
                    if (case == "close") connection.close() else port.send(7)
                    throw refused
                }
                val thrown = runCatching { connection.callAwaited(1) }.exceptionOrNull()
                assertTrue(case, thrown === refused)
                assertTrue(case, connection.isClosed)
                // Late either way, so ignored.
                port.sink.complete(1)
                runCurrent()
                assertEquals(case, if (case == "fault") 1 else 0, port.faults.size)
            }
        }
    }

    // Until the port can be asked to cancel, cancelling the coroutine does not end its wait: the call returns once
    // its work completes, and then throws the coroutine's cancellation.
    @Test
    fun aCancelledCoroutineGoesOnWaitingAndThrowsOnceTheCallHasCompleted() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        val job = start(1)
        job.cancel()
        runCurrent()
        assertTrue(log.isEmpty())
        assertTrue(job.isActive.not() && !job.isCompleted)
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("cancelled 1"), log)
        assertTrue(job.isCancelled && job.isCompleted)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aCoroutineCancelledBeforeItCallsStillRunsTheMember() = runTest {
        posting()
        port.onRunAwaited = { _, _, _ -> false }
        val job = CoroutineScope(UnconfinedTestDispatcher(testScheduler)).launch {
            currentCoroutineContext().cancel()
            try {
                connection.callAwaited(5)
                log += "returned 5"
            } catch (cancelled: CancellationException) {
                log += "cancelled 5"
                throw cancelled
            }
        }
        assertEquals(listOf(5 to 1L), port.awaited)
        assertTrue(log.isEmpty())
        port.sink.complete(1)
        runCurrent()
        assertEquals(listOf("cancelled 5"), log)
        assertTrue(job.isCancelled)
    }

    @Test
    fun aPreviewPortCompletesACallWhenItsHandlerReturns() = runTest {
        val preview = OahuPreviewPort()
        val screen = OahuConnection(preview)
        screen.resumeDispatcher = Untouched
        preview.onMethod(2) { reader ->
            val value = reader.readInt()
            return@onMethod { log += "handled $value" }
        }
        screen.callAwaited(2) { it.writeInt(8) }
        log += "returned"
        assertEquals(listOf("handled 8", "returned"), log)
        assertEquals(listOf(2), preview.calls.map { it.member })
        screen.close()
    }

    @Test
    fun aPreviewPortRunsAnAwaitedMemberAsAnOrdinaryOne() {
        val preview = OahuPreviewPort()
        OahuConnection(preview)
        var ran = 0
        preview.onMethod(1) { { ran++ } }
        assertTrue(preview.runAwaited(1, 1, ByteBuffer.allocate(0)))
        assertEquals(1, ran)
        assertThrows(IllegalStateException::class.java) { OahuPreviewPort().runAwaited(1, 1, ByteBuffer.allocate(0)) }
    }
}
