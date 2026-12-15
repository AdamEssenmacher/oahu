package com.adamessenmacher.oahu.smoke

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import com.adamessenmacher.oahu.runtime.subscribeKeyedList
import java.nio.Buffer
import java.nio.ByteBuffer

/** Called from the Android smoke activity by JNI name. */
public object BridgeProbe {
    /** A Kotlin implementation that managed code can call through the binding. */
    @JvmStatic
    public fun forwardingPort(port: OahuPort): OahuPort = object : OahuPort by port {}

    @JvmStatic
    public fun verifyCalls(port: OahuPort) {
        val seen = mutableListOf<Int>()
        OahuConnection(port).use { screen ->
            screen.subscribe(0, OahuReader::readInt) { value ->
                seen += value
                if (value == 1) screen.call(0) { it.writeInt(22) }
            }
            check(seen == listOf(1, 22)) { "Missing replay or nested call: $seen" }
            for (direct in listOf(false, true)) {
                val next = if (direct) 320 else -120
                val bytes = OahuWriter.encode { it.writeInt(next) }
                val storage = if (direct) ByteBuffer.allocateDirect(bytes.size + 5) else ByteBuffer.allocate(bytes.size + 5)
                (storage as Buffer).position(1)
                val sliced = storage.slice()
                (sliced as Buffer).position(2)
                sliced.put(bytes)
                (sliced as Buffer).flip().position(2)
                val argument = sliced.asReadOnlyBuffer()
                port.run(0, argument)
                check(argument.position() == 2 && argument.remaining() == bytes.size)
                check(seen.last() == next)
            }
            screen.call(1)
            check(seen.last() == 321)
            screen.unsubscribe(0)
            screen.call(1)
            check(seen == listOf(1, 22, -120, 320, 321))
        }
    }

    @JvmStatic
    public fun verifyReadOnlyMessages(port: OahuPort) {
        val received = mutableListOf<Pair<Boolean, Int>>()
        port.connect(object : OahuSink {
            override fun receive(stream: Int, message: ByteBuffer?) {
                received += message!!.isReadOnly to message.remaining()
            }

            override fun complete(call: Long) = error("No call was run awaited.")
        })
        port.subscribe(0)
        port.unsubscribe(0)
        check(received.size == 1 && received[0].first && received[0].second > 0) { "Writable or missing replay: $received" }
    }

    @JvmStatic
    public fun verifyRejectedBatch(port: OahuPort) {
        OahuConnection(port).use { screen ->
            val rows = screen.subscribeKeyedList(1, { it }, OahuReader::readString)
            check(rows.value == listOf("a"))
            screen.call(2)
            check(screen.isClosed && rows.value == listOf("a"))
        }
    }
}
