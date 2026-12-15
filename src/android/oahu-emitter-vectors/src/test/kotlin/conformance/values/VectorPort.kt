@file:OptIn(OahuGeneratedApi::class)

package conformance.values

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import java.nio.ByteBuffer

/**
 * Reads and writes one message through a connection, as a generated model does, so that the generated codecs run
 * against the runtime's public surface alone: a read is a message delivered on stream 0, and a write is the argument of
 * a call of member 0.
 */
internal class VectorPort : OahuPort {
    private var sink: OahuSink? = null
    private var fault: String? = null
    private var argument: ByteArray? = null

    override fun connect(sink: OahuSink) {
        this.sink = sink
    }

    override fun subscribe(stream: Int) {}

    override fun unsubscribe(stream: Int) {}

    override fun run(member: Int, argument: ByteBuffer) {
        this.argument = ByteArray(argument.remaining()).also { argument.get(it) }
    }

    override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean {
        run(member, argument)
        return true
    }

    override fun cancel(call: Long) {}

    override fun reportFault(message: String) {
        fault = message
    }

    /** What reading a message gives: the value, or the reason the connection reported for refusing it. */
    sealed interface Read {
        data class Value(val value: Any?) : Read
        data class Rejected(val reason: String) : Read
    }

    companion object {
        private val reasonOfFault = Regex("""^Stream 0 failed during delivery: ([a-z0-9-]+) at byte offset \d+$""")

        fun read(bytes: ByteArray, read: (OahuReader) -> Any?): Read {
            val port = VectorPort()
            val connection = OahuConnection(port)
            var value: Read? = null
            connection.subscribe(0, read) { value = Read.Value(it) }
            checkNotNull(port.sink).receive(0, ByteBuffer.wrap(bytes))
            connection.close()
            port.fault?.let { fault ->
                val reason = checkNotNull(reasonOfFault.find(fault)) { "The connection faulted for another reason: $fault" }
                return Read.Rejected(reason.groupValues[1])
            }
            return checkNotNull(value) { "The message was neither read nor rejected." }
        }

        /** The bytes written, or the exception the writer refused the value with. */
        fun write(write: (OahuWriter) -> Unit): Result<ByteArray> {
            val port = VectorPort()
            val connection = OahuConnection(port)
            return try {
                connection.call(0, write)
                Result.success(checkNotNull(port.argument))
            } catch (refused: Exception) {
                Result.failure(refused)
            } finally {
                connection.close()
            }
        }
    }
}
