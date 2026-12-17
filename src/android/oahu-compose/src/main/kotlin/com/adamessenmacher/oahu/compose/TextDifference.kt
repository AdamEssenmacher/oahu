package com.adamessenmacher.oahu.compose

import android.icu.text.BreakIterator
import androidx.compose.ui.text.TextRange
import java.util.Locale

/**
 * How one text differs from another, as one contiguous replacement, and where an offset of one is in the other: what a
 * text field bound to a model uses to keep the caret in place when it shows the value the model settled on instead of
 * the text the user typed. A text is a list of units, each one grapheme as [graphemes] splits it, so no replacement and
 * no offset splits an emoji with a modifier or a joiner, or a letter with a combining mark. Offsets count units, except
 * where a function says it takes UTF-16 offsets, as a text field's selection does. Nothing here splits a text itself.
 */
internal object TextDifference {
    /**
     * The length of the longest common prefix of [x] and [y], and of the longest common suffix that does not overlap it
     * in either text. `x[prefix until x.size - suffix]` is then replaced by `y[prefix until y.size - suffix]`, and both
     * are empty when the texts are equal.
     */
    fun affixes(x: List<String>, y: List<String>): Affixes {
        var prefix = 0
        while (prefix < x.size && prefix < y.size && x[prefix] == y[prefix]) prefix++
        var suffix = 0
        while (suffix < x.size - prefix && suffix < y.size - prefix && x[x.size - 1 - suffix] == y[y.size - 1 - suffix]) {
            suffix++
        }
        return Affixes(prefix, suffix)
    }

    /**
     * Where unit offset [offset] of [x], a caret, is in [y]: an offset in the common suffix keeps its distance from the
     * end, one in the common prefix is the same, and one strictly inside the part of [x] that differs goes to the end of
     * the part of [y] that replaces it. The suffix wins where both hold, which is where [x] has nothing in the part that
     * differs, so text added exactly at the caret comes before it: "5" at 1 is "5.00" at 4.
     */
    fun map(offset: Int, x: List<String>, y: List<String>): Int = map(offset, affixes(x, y), x.size, y.size, true)

    /**
     * [map] with the [affixes] of texts of [xSize] and [ySize] units already found, the suffix winning where both hold
     * when [suffixFirst] is true, and the prefix otherwise.
     */
    private fun map(offset: Int, affixes: Affixes, xSize: Int, ySize: Int, suffixFirst: Boolean): Int {
        val (prefix, suffix) = affixes
        val inSuffix = offset >= xSize - suffix
        val inPrefix = offset <= prefix
        if (inSuffix && (suffixFirst || !inPrefix)) return ySize - (xSize - offset)
        if (inPrefix) return offset
        return ySize - suffix
    }

    /**
     * Where [selection] of [x] is in [y], in UTF-16 offsets as a text field counts them: each end is turned into units,
     * mapped through affixes found once, and turned back. The start, and a caret, is mapped as [map] maps an offset; the
     * end lets the prefix win where both hold, so text added right after a selection, or right before it, stays outside
     * it. The start then never comes after the end. A reversed selection, whose start is after its end, stays reversed.
     */
    fun map(selection: TextRange, x: List<String>, y: List<String>): TextRange {
        val affixes = affixes(x, y)
        val from = units(selection.min, x)
        val to = units(selection.max, x)
        // Ends in one unit, as a caret is, or both inside one emoji, are one offset, mapped as a caret.
        val start = map(from, affixes, x.size, y.size, true)
        val end = if (to == from) start else map(to, affixes, x.size, y.size, false)
        val mapped = TextRange(utf16(start, y), utf16(end, y))
        return if (selection.reversed) TextRange(mapped.end, mapped.start) else mapped
    }

    /**
     * The unit offset of UTF-16 offset [offset] of [text]. An offset inside a unit, between the code points of an emoji
     * or before a combining mark, goes to that unit's start; one past the end, to the end.
     */
    fun units(offset: Int, text: List<String>): Int {
        var length = 0
        var count = 0
        for (unit in text) {
            length += unit.length
            if (length > offset) break
            count++
        }
        return count
    }

    /** The UTF-16 offset of unit offset [offset] of [text]; one past the end is the end. */
    fun utf16(offset: Int, text: List<String>): Int {
        var length = 0
        for (index in 0 until minOf(maxOf(0, offset), text.size)) length += text[index].length
        return length
    }
}

/** The common prefix and the common suffix that does not overlap it, in units. */
internal data class Affixes(val prefix: Int, val suffix: Int)

/** [text] split into its graphemes, the user-perceived characters, as Android's ICU finds them. */
internal fun graphemes(text: String): List<String> {
    val iterator = BreakIterator.getCharacterInstance(Locale.ROOT)
    iterator.setText(text)
    val units = ArrayList<String>(text.length)
    var start = iterator.first()
    var end = iterator.next()
    while (end != BreakIterator.DONE) {
        units += text.substring(start, end)
        start = end
        end = iterator.next()
    }
    return units
}
