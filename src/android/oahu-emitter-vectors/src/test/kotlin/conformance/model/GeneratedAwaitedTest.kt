@file:OptIn(OahuGeneratedApi::class, ExperimentalCoroutinesApi::class)

package conformance.model

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuPreviewPort
import conformance.names.Box
import conformance.names.BoxCodec
import conformance.names.Flow
import conformance.names.FlowCodec
import conformance.names.KProperty
import conformance.names.Members
import conformance.names.OahuConnection
import conformance.names.OahuConnectionCodec
import conformance.names.T
import conformance.names.TCodec
import java.nio.ByteBuffer
import java.time.Duration
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

/**
 * Awaits the generated model's suspend forms, awaitX, of the contract Members' Task methods, through a port that leaves
 * each awaited call waiting until the test completes it. The connection resumes and cancels in later turns of
 * Dispatchers.Main, which the test sets to its own dispatcher, so that each turn runs only when the test lets it.
 */
class GeneratedAwaitedTest {
    private val main = StandardTestDispatcher()

    @Before
    fun setMain() = Dispatchers.setMain(main)

    @After
    fun resetMain() = Dispatchers.resetMain()

    /** The exporter's replays, from a preview port, with each awaited call recorded and left waiting. */
    private class AwaitingPort(private val preview: OahuPreviewPort = OahuPreviewPort()) : OahuPort by preview {
        lateinit var sink: OahuSink
        val runs = mutableListOf<Pair<Int, ByteArray>>()
        val awaited = mutableListOf<Triple<Int, Long, ByteArray>>()
        val cancels = mutableListOf<Long>()

        init {
            preview.setState(0) { FlowCodec.write(it, Flow(7)) }
            preview.setState(1) { it.writeString("first") }
            preview.setState(2) { it.writeBool(false) }
            preview.setList(5, listOf<Box>(), { it.key }, BoxCodec::read, BoxCodec::write)
            preview.setState(6) { writer -> writer.writeNullable(null as T?) { _, value -> TCodec.write(writer, value) } }
            preview.setState(7) { writer -> writer.writeList(listOf<OahuConnection>()) { _, item -> OahuConnectionCodec.write(writer, item) } }
            preview.setState(8) { it.writeNullable(null as Duration?) { _, _ -> } }
            preview.setState(9) { it.writeInt(4) }
            preview.setList(10, emptyList<Box>(), { it.key }, BoxCodec::read, BoxCodec::write)
            preview.setState(11) { it.writeNullable(null as Int?) { _, _ -> } }
        }

        override fun connect(sink: OahuSink) {
            this.sink = sink
            preview.connect(sink)
        }

        override fun run(member: Int, argument: ByteBuffer) {
            runs += member to argument.bytes()
        }

        override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean {
            awaited += Triple(member, call, argument.bytes())
            return false
        }

        override fun cancel(call: Long) {
            cancels += call
        }

        private fun ByteBuffer.bytes() = ByteArray(remaining()).also { get(it) }
    }

    private val port = AwaitingPort()
    private val model = Members(port)
    private val log = mutableListOf<String>()

    // Starts an awaited call in a coroutine of its own, which logs how it ended.
    private fun TestScope.start(call: suspend () -> Unit): Job =
        launch(UnconfinedTestDispatcher(testScheduler)) {
            try {
                call()
                log += "returned"
            } catch (cancelled: CancellationException) {
                log += "cancelled"
                throw cancelled
            }
        }

    @Test
    fun anAwaitedCallRunsItsMemberWithItsArgumentAndReturnsWhenItCompletes() = runTest(main) {
        model.call(KProperty.Some)
        val job = start { model.awaitCall(KProperty.Some) }

        // The member's number and the bytes the form that returns at once sends, on a call of its own id.
        val (member, call, argument) = port.awaited.single()
        assertEquals(3, member)
        assertEquals(1L, call)
        assertArrayEquals(port.runs.single().second, argument)
        assertEquals(3, port.runs.single().first)
        runCurrent()
        assertTrue(log.isEmpty())
        assertFalse(job.isCompleted)

        port.sink.complete(call)
        // It resumes in a later turn of the main thread, not inside the completion.
        assertTrue(log.isEmpty())
        runCurrent()
        assertEquals(listOf("returned"), log)
        assertTrue(job.isCompleted && !job.isCancelled)
        assertTrue(port.cancels.isEmpty())
        model._close()
    }

    @Test
    fun aMethodOfNoValueIsAwaitedWithNoBytes() = runTest(main) {
        val job = start { model.awaitReturn() }

        val (member, call, argument) = port.awaited.single()
        assertEquals(0, member)
        assertEquals(0, argument.size)
        port.sink.complete(call)
        runCurrent()
        assertEquals(listOf("returned"), log)
        assertTrue(job.isCompleted)
        model._close()
    }

    @Test
    fun cancellingTheCoroutineCancelsTheCallAndThrowsOnceItsWorkHasEnded() = runTest(main) {
        val job = start { model.awaitSubscribeEvents(listOf(null, Duration.ofMillis(1))) }
        val call = port.awaited.single().second

        job.cancel()
        runCurrent()
        assertEquals(listOf(call), port.cancels)
        // The cancel does not end the wait.
        assertTrue(log.isEmpty())
        assertFalse(job.isCompleted)

        port.sink.complete(call)
        runCurrent()
        assertEquals(listOf("cancelled"), log)
        assertTrue(job.isCancelled && job.isCompleted)
        assertEquals(listOf(call), port.cancels)
        model._close()
    }

    @Test
    fun closingTheModelReturnsAWaitingCall() = runTest(main) {
        val job = start { model.awaitCallAwaited(Flow(2)) }
        assertEquals(11, port.awaited.single().first)

        model._close()
        runCurrent()
        assertEquals(listOf("returned"), log)
        assertTrue(job.isCompleted)
        assertTrue(port.cancels.isEmpty())
    }

    // A preview's port runs a member awaited as it runs it, and answers that its work is over: the call returns, without
    // suspending, once the handler has run.
    @Test
    fun awaitingAMethodInAPreviewReturnsOnceItsHandlerRan() = runTest(main) {
        val calls = mutableListOf<Any?>()
        val preview = Members.preview {
            setFun(Flow(7))
            setIs("first")
            setIsOpen(false)
            setIn(emptyList())
            setPort(null)
            setOpenSubscription(emptyList())
            setLasts(null)
            setPreview(conformance.names.Preview(4))
            setList(emptyList())
            setState(null)
            onReturn { calls.add("return") }
            onCall { calls.add(it) }
        }

        preview.awaitReturn()
        assertEquals(listOf<Any?>("return"), calls)
        preview.awaitCall(KProperty.None)
        assertEquals(listOf("return", KProperty.None), calls)
        // An unanswered method returns at once too.
        preview.awaitCallAwaited(Flow(1))
        assertEquals(2, calls.size)
        preview._close()
        model._close()
    }
}
