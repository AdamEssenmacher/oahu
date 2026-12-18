package com.adamessenmacher.oahu.compose

import android.icu.text.BreakIterator
import androidx.compose.ui.text.TextRange
import java.util.Locale

/**
 * How one text differs from another, as one contiguous replacement, and where an offset of one is in the other: what a
 * text field bound to a model uses to keep the caret in place when it shows the value the model settled on instead of
 * the text the user typed, and to make a key typed on a text the model has since changed to the model's value. A text
 * is a list of units, each one grapheme as [graphemes] splits it, so no replacement and no offset splits an emoji with
 * a modifier or a joiner, or a letter with a combining mark. Offsets count units, except where a function says it
 * takes UTF-16 offsets, as a text field's selection does. Nothing here splits a text itself, except [place].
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
     * The user's one change of [base], the UTF-16 range [start] to [end] replaced with [replacement], made to [model]
     * instead, where the model changed [base] by itself. Null when the change has no place in [model], and the model's
     * value is to win.
     *
     * The part of [base] the model may have changed runs from p to n - s, in graphemes, where n is the length of
     * [base]: P and S are the full common prefix and suffix of [base] and [model], each up to the shorter text and
     * found without regard to the other, d is the length by which they overlap there, and p = P - d, s = S - d. The
     * model only added text when [model] is longer and P + S is at least n. The change has a place when it lies in
     * text the model did not change: a replacement of something that ends at p or before, or starts at n - s or
     * after; an insertion before p or after n - s, or at p or n - s too when the model did not only add text, as
     * where it only added it cannot be told which side of the added text the insertion goes. Each end of the change
     * must be between two graphemes of [base], and the model's part must start and end between two graphemes of the
     * text made, so the change does not join a grapheme with what the model changed: "🇺" typed before a model's
     * "🇸" has no place.
     *
     * [selectionBefore], of [base], and [selectionAfter], the selection the change left in the typed text, are carried
     * too, each as a whole or not at all. A selection that lies within the change's own text, ends included, as the
     * caret a key was typed at and the caret it leaves, goes with the change. Otherwise each end has one place by
     * itself: an end up to the start of the model's part stays, and one from its end on moves by the difference in
     * length. An end strictly inside the model's part, or anywhere from its start to its end where the model only
     * added text, has no place, and then neither has the change. Reversed selections stay reversed.
     *
     * So "c" typed at the end of "ab" over the model's "zz" gives "zzc", and a backspace at the end of "Hello" over
     * "Goodbye world" has no place, as it touches what the model changed; nor has "x" typed at the end of "abc" over
     * the model's "aZbc" when the keyboard then selects "a", as that selection's end is where the model added "Z".
     */
    fun place(
        base: String,
        model: String,
        start: Int,
        end: Int,
        replacement: String,
        selectionBefore: TextRange,
        selectionAfter: TextRange,
    ): Placed? {
        val baseUnits = graphemes(base)
        val modelUnits = graphemes(model)
        val us = units(start, baseUnits)
        val ue = units(end, baseUnits)
        if (utf16(us, baseUnits) != start || utf16(ue, baseUnits) != end) return null
        val n = baseUnits.size
        val m = modelUnits.size
        val shorter = minOf(n, m)
        var fullPrefix = 0
        while (fullPrefix < shorter && baseUnits[fullPrefix] == modelUnits[fullPrefix]) fullPrefix++
        var fullSuffix = 0
        while (fullSuffix < shorter && baseUnits[n - 1 - fullSuffix] == modelUnits[m - 1 - fullSuffix]) fullSuffix++
        val overlap = maxOf(0, fullPrefix + fullSuffix - shorter)
        val p = fullPrefix - overlap
        val s = fullSuffix - overlap
        val onlyAdded = m > n && fullPrefix + fullSuffix >= n
        val before = if (us < ue) ue <= p else us < p || (us == p && !onlyAdded)
        val after = !before && if (us < ue) us >= n - s else us > n - s || (us == n - s && !onlyAdded)
        if (!before && !after) return null
        // The prefix and the suffix are the same in both texts, so the change keeps its UTF-16 range before the
        // model's part and moves by the difference in length after it.
        val shift = model.length - base.length
        val at = if (before) start else start + shift
        val text = model.substring(0, at) + replacement + model.substring(if (before) end else end + shift)
        val grown = replacement.length - (end - start)
        // The model's part, in the typed text and in the text made.
        val typedStart = utf16(p, baseUnits) + if (before) grown else 0
        val typedEnd = utf16(n - s, baseUnits) + if (before) grown else 0
        val textUnits = graphemes(text)
        val partStart = typedStart
        val partEnd = typedEnd + shift
        if (utf16(units(partStart, textUnits), textUnits) != partStart) return null
        if (utf16(units(partEnd, textUnits), textUnits) != partEnd) return null
        /** [selection], of a text where the change is [editStart] to [editEnd] and the model's part [from] to [to]. */
        fun carry(selection: TextRange, editStart: Int, editEnd: Int, from: Int, to: Int): TextRange? {
            if (selection.min >= editStart && selection.max <= editEnd) {
                return if (before) selection else TextRange(selection.start + shift, selection.end + shift)
            }
            fun carry(offset: Int): Int? = when {
                onlyAdded && offset in from..to -> null
                offset <= from -> offset
                offset >= to -> offset + shift
                else -> null
            }
            return TextRange(carry(selection.start) ?: return null, carry(selection.end) ?: return null)
        }
        val baseFrom = utf16(p, baseUnits)
        val baseTo = utf16(n - s, baseUnits)
        val carriedBefore = carry(selectionBefore, start, end, baseFrom, baseTo) ?: return null
        val carriedAfter = carry(selectionAfter, start, start + replacement.length, typedStart, typedEnd) ?: return null
        return Placed(text, at, before, carriedBefore, carriedAfter)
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

/**
 * A user's change made to the model's value by [TextDifference.place]: the [text] made, the UTF-16 offset [at] of the
 * replacement in it, whether the change was placed [before] the model's part or after it, the selection from before
 * the change carried into the model's value, [selectionBefore], and the selection the change left carried into
 * [text], [selectionAfter].
 */
internal data class Placed(
    val text: String,
    val at: Int,
    val before: Boolean,
    val selectionBefore: TextRange,
    val selectionAfter: TextRange,
)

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
