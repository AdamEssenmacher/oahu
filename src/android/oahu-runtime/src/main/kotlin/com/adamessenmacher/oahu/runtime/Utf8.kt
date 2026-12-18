package com.adamessenmacher.oahu.runtime

// The reader decodes UTF-8 here and not with the platform. String(bytes, UTF_8) repairs ill-formed bytes, and a
// CharsetDecoder, which reports them, costs a call into the platform's converter for each string: on a Pixel 9 Pro XL
// about 2 µs for a short string, against about 0.06 µs here.

/** Whether every byte of bytes[0, length) is ASCII. It reads eight bytes at a time while eight are left. */
internal fun isAscii(bytes: ByteArray, length: Int): Boolean {
    var index = 0
    while (index + 8 <= length) {
        val any = bytes[index].toInt() or bytes[index + 1].toInt() or bytes[index + 2].toInt() or
            bytes[index + 3].toInt() or bytes[index + 4].toInt() or bytes[index + 5].toInt() or
            bytes[index + 6].toInt() or bytes[index + 7].toInt()
        // A byte of 0x80 or more is negative, and so is anything joined to it with "or".
        if (any < 0) return false
        index += 8
    }
    while (index < length) {
        if (bytes[index] < 0) return false
        index++
    }
    return true
}

/**
 * Decodes bytes[0, length) into [chars], which holds at least [length] chars, and returns the count of chars written.
 * Returns -1 for bytes that are not well-formed UTF-8 by table 3-7 of the Unicode Standard: a stray or missing
 * continuation byte, an overlong form, an encoded surrogate, a value above U+10FFFF, or a sequence that [length] cuts
 * short. It never reads a byte at or after [length].
 */
internal fun decodeUtf8(bytes: ByteArray, length: Int, chars: CharArray): Int {
    var index = 0
    var count = 0
    while (index < length) {
        val lead = bytes[index].toInt()
        if (lead >= 0) {
            chars[count++] = lead.toChar()
            index++
            continue
        }
        val first = lead and 0xff
        // 0x80 to 0xbf continue a sequence, and 0xc0 and 0xc1 could only start an overlong form.
        if (first < 0xc2) return -1
        if (first < 0xe0) {
            if (index + 1 >= length) return -1
            val second = bytes[index + 1].toInt()
            if ((second and 0xc0) != 0x80) return -1
            chars[count++] = (((first and 0x1f) shl 6) or (second and 0x3f)).toChar()
            index += 2
        } else if (first < 0xf0) {
            if (index + 2 >= length) return -1
            val second = bytes[index + 1].toInt() and 0xff
            val third = bytes[index + 2].toInt()
            // After 0xe0, a second byte below 0xa0 is an overlong form. After 0xed, one above 0x9f is a surrogate.
            val low = if (first == 0xe0) 0xa0 else 0x80
            val high = if (first == 0xed) 0x9f else 0xbf
            if (second < low || second > high || (third and 0xc0) != 0x80) return -1
            chars[count++] = (((first and 0x0f) shl 12) or ((second and 0x3f) shl 6) or (third and 0x3f)).toChar()
            index += 3
        } else if (first < 0xf5) {
            if (index + 3 >= length) return -1
            val second = bytes[index + 1].toInt() and 0xff
            val third = bytes[index + 2].toInt()
            val fourth = bytes[index + 3].toInt()
            // After 0xf0, a second byte below 0x90 is an overlong form. After 0xf4, one above 0x8f passes U+10FFFF.
            val low = if (first == 0xf0) 0x90 else 0x80
            val high = if (first == 0xf4) 0x8f else 0xbf
            if (second < low || second > high || (third and 0xc0) != 0x80 || (fourth and 0xc0) != 0x80) return -1
            val scalar = ((first and 0x07) shl 18) or ((second and 0x3f) shl 12) or ((third and 0x3f) shl 6) or
                (fourth and 0x3f)
            // The surrogate pair of a scalar value from U+10000: 0xd7c0 is 0xd800 less the 0x10000 shifted down by ten.
            chars[count++] = (0xd7c0 + (scalar ushr 10)).toChar()
            chars[count++] = (0xdc00 + (scalar and 0x3ff)).toChar()
            index += 4
        } else {
            return -1
        }
    }
    return count
}
