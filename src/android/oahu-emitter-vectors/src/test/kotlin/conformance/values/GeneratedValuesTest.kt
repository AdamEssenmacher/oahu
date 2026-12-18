@file:OptIn(OahuGeneratedApi::class)

package conformance.values

import com.adamessenmacher.oahu.runtime.OahuBytes
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import java.lang.reflect.Modifier
import java.math.BigInteger
import java.time.Duration
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * What the vectors do not show of the generated value types: their shapes, the rows, the duration's edges and what a
 * day and a time of day cannot hold.
 */
class GeneratedValuesTest {
    @Test
    fun everyDeclaredTypeHasItsCodecInTheVectorSuite() {
        assertEquals(Values.types.keys, Values.codecs.keys)
    }

    // Each record's field is a public JVM field with no getter, and a row's key is too.
    @Test
    fun aRecordsFieldsArePublicJvmFields() {
        val point: Point = Point(1, -1)
        val x: Int = point.x
        assertEquals(1, x)
        for (name in listOf("x", "y")) {
            assertTrue(Modifier.isPublic(Point::class.java.getField(name).modifiers))
            assertTrue(Point::class.java.methods.none { it.name == "get" + name.uppercase() })
        }
        assertEquals("k", TaskRow("k", "t", false).key)
        assertTrue(Modifier.isPublic(TaskRow::class.java.getField("key").modifiers))
    }

    // A union is a sealed interface with its cases nested in it; a case with no fields is a data object.
    @Test
    fun aUnionsCasesAreNestedAndOneWithNoFieldsIsAnObject() {
        val screens: List<Screen> = listOf(Screen.Loading, Screen.Failed("x"), Screen.Ready(Point(0, 0), listOf(1)))
        assertTrue(Screen::class.java.isInterface)
        assertEquals(setOf("Loading", "Failed", "Ready"), Screen::class.java.declaredClasses.map { it.simpleName }.toSet())
        assertSame(Screen.Loading, screens[0])
        assertEquals(Screen.Failed("x"), Screen.Failed("x"))
        assertSame(Empty, roundTrip(Empty, EmptyCodec::read, EmptyCodec::write))
    }

    // A row's union declares the key, and each case's Key field is it.
    @Test
    fun aRowUnionDeclaresItsKey() {
        val rows: List<Row> = listOf(Row.Header("h", "Today"), Row.Line("l", "Milk"))
        assertEquals(listOf("h", "l"), rows.map { it.key })
    }

    @Test
    fun anEnumIsItsEntriesInOrder() {
        assertEquals(listOf("High", "Low", "Normal"), Priority.entries.map { it.name })
    }

    // The rows of the batch vectors, which the model's suite runs, through their codecs here.
    @Test
    fun rowsRoundTrip() {
        val task = TaskRow("a", "Milk", true)
        assertEquals(task, roundTrip(task, TaskRowCodec::read, TaskRowCodec::write))
        val tree = KeyedTree("root", listOf(KeyedTree("leaf", emptyList())))
        assertEquals(tree, roundTrip(tree, KeyedTreeCodec::read, KeyedTreeCodec::write))
        assertArrayEquals("01610000".hexToByteArray(), write(TaskRow("a", "", false)) { w, v -> TaskRowCodec.write(w, v) })
    }

    // Every count of ticks a long holds is a duration, read and written back exactly.
    @Test
    fun aDurationHoldsEveryCountOfTicks() {
        for (ticks in listOf(Long.MIN_VALUE, Long.MIN_VALUE + 1, -10_000_001L, -1L, 0L, 1L, 10_000_000L, Long.MAX_VALUE - 1, Long.MAX_VALUE)) {
            val bytes = zigzag(ticks)
            val read = VectorPort.read(sampler(bytes)) { SamplerCodec.read(it) }
            val took = ((read as VectorPort.Read.Value).value as Sampler).took
            assertEquals("$ticks", BigInteger.valueOf(ticks).multiply(BigInteger.valueOf(100)), BigInteger.valueOf(took.seconds).multiply(BigInteger.TEN.pow(9)).add(BigInteger.valueOf(took.nano.toLong())))
            assertArrayEquals("$ticks", sampler(bytes), write(read.value as Sampler) { w, v -> SamplerCodec.write(w, v) })
        }
    }

    // A part of a tick is rounded down, towards the earlier time, as an instant's part of a millisecond is.
    @Test
    fun aPartOfATickIsRoundedDown() {
        for ((nanos, ticks) in listOf(99L to 0L, 100L to 1L, 199L to 1L, -1L to -1L, -100L to -1L, -101L to -2L)) {
            assertArrayEquals("$nanos ns", sampler(zigzag(ticks)), write(sample(Duration.ofNanos(nanos))) { w, v -> SamplerCodec.write(w, v) })
        }
    }

    // A duration of more ticks than a long holds is refused, and nothing is written.
    @Test
    fun aDurationBeyondALongOfTicksIsRefused() {
        val beyond = listOf(
            Duration.ofSeconds(922_337_203_685L, 477_580_800L),
            Duration.ofSeconds(-922_337_203_686L, 522_419_100L),
            Duration.ofSeconds(Long.MAX_VALUE),
            Duration.ofSeconds(Long.MIN_VALUE),
        )
        for (duration in beyond) {
            val refused = VectorPort.write { SamplerCodec.write(it, sample(duration)) }.exceptionOrNull()
            assertTrue("$duration: $refused", refused is ArithmeticException)
        }
    }

    // A time of day's part of a tick is rounded down, as a duration's is, so its last 1 to 99 nanoseconds are not written.
    @Test
    fun aTimeOfDaysPartOfATickIsRoundedDown() {
        for ((nanos, ticks) in listOf(0L to "00", 99L to "00", 100L to "02", 199L to "02", 86_399_999_999_999L to "feffcda6a532")) {
            assertArrayEquals("$nanos ns", "00${ticks}00".hexToByteArray(), write(Schedule(null, LocalTime.ofNanoOfDay(nanos), emptyList())) { w, v -> ScheduleCodec.write(w, v) })
        }
    }

    // A LocalDate holds years a day cannot, and the codec refuses one outside years 0001 through 9999, wherever it is.
    @Test
    fun aDayOutsideTheValidYearsIsRefused() {
        for (schedule in listOf(
            Schedule(LocalDate.of(0, 12, 31), LocalTime.MIDNIGHT, emptyList()),
            Schedule(null, LocalTime.MIDNIGHT, listOf(LocalDate.of(1, 1, 1), LocalDate.of(10_000, 1, 1))),
        )) {
            val refused = VectorPort.write { ScheduleCodec.write(it, schedule) }.exceptionOrNull()
            assertTrue("$schedule: $refused", refused is IllegalArgumentException)
            assertEquals("day-range", refused!!.message)
        }
        assertArrayEquals("01f3e4570000".hexToByteArray(), write(Schedule(LocalDate.of(1, 1, 1), LocalTime.MIDNIGHT, emptyList())) { w, v -> ScheduleCodec.write(w, v) })
    }

    // A record of bytes is equal to another of the same bytes, as a data class of ByteArray fields would not be, and
    // keeps no array it was given or read from.
    @Test
    fun aRecordOfBytesIsEqualByContent() {
        val content = byteArrayOf(1, 2, 3)
        val attachment = Attachment("a", OahuBytes(content), null)
        content[0] = 9
        val read = roundTrip(attachment, AttachmentCodec::read, AttachmentCodec::write)
        assertEquals(Attachment("a", OahuBytes(byteArrayOf(1, 2, 3)), null), attachment)
        assertEquals(attachment, read)
        assertEquals(attachment.hashCode(), read.hashCode())
        assertEquals(Payload.Raw(OahuBytes(byteArrayOf(-1))), roundTrip(Payload.Raw(OahuBytes(byteArrayOf(-1))), PayloadCodec::read, PayloadCodec::write))
    }

    private fun <T : Any> roundTrip(value: T, read: (OahuReader) -> T, write: (OahuWriter, T) -> Unit): Any? =
        (VectorPort.read(write(value, write), read) as VectorPort.Read.Value).value

    private fun <T> write(value: T, write: (OahuWriter, T) -> Unit): ByteArray =
        VectorPort.write { write(it, value) }.getOrThrow()

    private fun sample(took: Duration) = Sampler(
        false, 0, 0L, 0.0, "", Instant.EPOCH, took, Priority.High, Screen.Loading, emptyList(), null, Tagged(Empty, 0),
    )

    // The bytes of a sample whose duration is the bytes given.
    private fun sampler(duration: ByteArray): ByteArray =
        "00".hexToByteArray() + "00".hexToByteArray() + "00".hexToByteArray() + ByteArray(8) + "00".hexToByteArray() + "00".hexToByteArray() +
            duration + "00".hexToByteArray() + "00".hexToByteArray() + "00".hexToByteArray() + "00".hexToByteArray() + "00".hexToByteArray()

    // A long as the wire writes it: zigzag, then a variable-length integer, written here from the page's rules.
    private fun zigzag(value: Long): ByteArray {
        var bits = (value shl 1) xor (value shr 63)
        val bytes = mutableListOf<Byte>()
        while (bits.toULong() >= 0x80uL) {
            bytes += ((bits and 0x7f) or 0x80).toByte()
            bits = bits ushr 7
        }
        bytes += bits.toByte()
        return bytes.toByteArray()
    }
}
