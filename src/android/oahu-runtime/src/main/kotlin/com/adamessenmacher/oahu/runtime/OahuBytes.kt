package com.adamessenmacher.oahu.runtime

import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer

/**
 * A run of bytes of any content, such as an image or a file, which never changes. Two values are equal when their bytes
 * are equal, so a data class that holds one compares by its content; a [ByteArray] is equal only to itself.
 *
 * The constructor copies the bytes it is given, and nothing hands out the bytes a value holds: [toByteArray] returns a
 * copy, and [asByteBuffer] a read-only view. [toString] gives the length only, because the content may be a secret.
 */
public class OahuBytes private constructor(private val content: ByteArray, @Suppress("UNUSED_PARAMETER") adopt: Adopt) {
    /**
     * A copy of [length] bytes of [bytes] from [offset]; by default, all of them from [offset] to the end. Throws
     * [IllegalArgumentException] when the range is not within [bytes]. Changing [bytes] later does not change the value.
     */
    public constructor(bytes: ByteArray, offset: Int = 0, length: Int = bytes.size - offset) :
        this(copyOfRange(bytes, offset, length), Adopt)

    /** The number of bytes. */
    public val size: Int get() = content.size

    /** Whether the value holds no bytes. */
    public fun isEmpty(): Boolean = content.isEmpty()

    /** The byte at [index]. Throws [IndexOutOfBoundsException] when [index] is not below [size]. */
    public operator fun get(index: Int): Byte = content[index]

    /** A new array of the bytes, such as for `BitmapFactory.decodeByteArray`. Each call copies them again. */
    public fun toByteArray(): ByteArray = content.copyOf()

    /**
     * A read-only buffer over the bytes, which copies nothing, such as for `ImageDecoder.createSource`. Each call
     * returns a new buffer at position 0, so buffers from separate calls have positions of their own. The buffer does
     * not expose an array: its `hasArray()` is false.
     */
    public fun asByteBuffer(): ByteBuffer = ByteBuffer.wrap(content).asReadOnlyBuffer()

    internal fun writeTo(output: ByteArrayOutputStream) = output.write(content, 0, content.size)

    override fun equals(other: Any?): Boolean = other is OahuBytes && content.contentEquals(other.content)

    override fun hashCode(): Int = content.contentHashCode()

    /** The length alone, such as `OahuBytes(1024 bytes)`, and never the content. */
    override fun toString(): String = if (content.size == 1) "OahuBytes(1 byte)" else "OahuBytes(${content.size} bytes)"

    public companion object {
        /** The value with no bytes. */
        @JvmField
        public val EMPTY: OahuBytes = OahuBytes(ByteArray(0), Adopt)

        // A value that keeps [owned]. Only for an array that nothing else holds or changes, such as one just read.
        internal fun adopt(owned: ByteArray): OahuBytes = if (owned.isEmpty()) EMPTY else OahuBytes(owned, Adopt)

        private fun copyOfRange(bytes: ByteArray, offset: Int, length: Int): ByteArray {
            // Compare with the size less the length, which cannot overflow as offset + length can.
            require(offset >= 0 && length >= 0 && offset <= bytes.size - length) {
                "The range of $length bytes from offset $offset is not within an array of ${bytes.size} bytes."
            }
            return bytes.copyOfRange(offset, offset + length)
        }
    }

    // Marks the constructor that keeps the array it is given, for an array no one else holds.
    private object Adopt
}
