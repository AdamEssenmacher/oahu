package com.adamessenmacher.oahu.smoke

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuReader
import java.nio.ByteBuffer
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * Called from the Android smoke activity by JNI name, on the main thread: calls run awaited through the port and
 * through a connection, as a generated model's suspend form will. What happens is logged, one line per event, for the
 * activity to read with [takeLog].
 */
public object AwaitedProbe {
    private val log = mutableListOf<String>()
    private var connection: OahuConnection? = null
    // The connection holds its port weakly, so a port this probe makes is held here until close. Nothing reads it, so
    // KotlinProbes.pro keeps the field through R8, which would otherwise drop the write and let the port be collected.
    private var logging: OahuPort? = null
    private var kept: Job? = null
    // The calls run on the main thread, where the connection resumes them.
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)

    /** Connects a sink of its own to [port], which logs each message's stream and each completion's id. */
    @JvmStatic
    public fun connectRecording(port: OahuPort) {
        port.connect(object : OahuSink {
            override fun receive(stream: Int, message: ByteBuffer?) {
                log += "receive $stream"
            }

            override fun complete(call: Long) {
                log += "complete $call"
            }
        })
    }

    /** Runs [member] awaited with [call] and no argument, straight through the port's JVM method. */
    @JvmStatic
    public fun runRaw(port: OahuPort, member: Int, call: Long): Boolean {
        val completed = port.runAwaited(member, call, ByteBuffer.allocateDirect(0))
        log += "ran awaited raw $member call $call returned $completed"
        return completed
    }

    /** Opens a connection on [port] with int stream 0, whose decodes and applies are logged. */
    @JvmStatic
    public fun open(port: OahuPort) {
        val screen = OahuConnection(port)
        connection = screen
        screen.subscribe(0, { reader: OahuReader -> reader.readInt().also { log += "decode 0 = $it" } }) {
            log += "apply 0 = $it"
        }
    }

    /** As [open], through a Kotlin port that forwards to [port] and logs each cancel it is sent. */
    @JvmStatic
    public fun openLoggingCancels(port: OahuPort) {
        val forwarding = object : OahuPort by port {
            override fun cancel(call: Long) {
                log += "cancel sent $call"
                port.cancel(call)
            }
        }
        logging = forwarding
        open(forwarding)
    }

    /** Cancels the coroutine of the last call [start] made. */
    @JvmStatic
    public fun cancelKept() {
        checkNotNull(kept).cancel()
        log += "cancelled the awaited coroutine"
    }

    /**
     * Runs [member] awaited through the connection, in a coroutine on the main dispatcher that starts at once, so the
     * call reaches the port within this call, and logs when the call returns.
     */
    @JvmStatic
    public fun start(member: Int) {
        val screen = checkNotNull(connection)
        kept = scope.launch(start = CoroutineStart.UNDISPATCHED) {
            log += "started awaited $member"
            try {
                screen.callAwaited(member)
                log += "awaited $member returned"
            } catch (cancelled: CancellationException) {
                log += "awaited $member returned cancelled"
                throw cancelled
            }
        }
    }

    @JvmStatic
    public fun close() {
        connection?.close()
        connection = null
        logging = null
    }

    /** The lines logged since the last call, one per line, and clears them. */
    @JvmStatic
    public fun takeLog(): String = log.joinToString("\n").also { log.clear() }
}
