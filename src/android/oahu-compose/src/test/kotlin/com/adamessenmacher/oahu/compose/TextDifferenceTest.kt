package com.adamessenmacher.oahu.compose

import androidx.compose.ui.text.TextRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * The text functions behind the caret of a bound text field, as tables of cases: each row is a label, the inputs and
 * what is expected. Offsets and lengths count graphemes unless a table says UTF-16, so the rows with emoji and
 * combining marks check that no replacement and no offset splits one. The rows are those of the Swift package's
 * `TextDifferenceTests`: its `affixes`, `maps`, `toCharacters`, `toUTF16` and `selections` tables, with the texts
 * split by [graphemes] on each SDK the tests run on. Rows marked "not in the Swift tables" are added here. Here the
 * common suffix wins a tie for a caret and a selection's start, and the common prefix for a selection's end, where the
 * Swift tables let the prefix win: rows marked "differs from the Swift tables" expect another value than theirs.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class TextDifferenceTest {
    private class Affixes(val label: String, val x: String, val y: String, val prefix: Int, val suffix: Int)

    private val affixes = listOf(
        Affixes("equal texts", "abc", "abc", 3, 0),
        Affixes("both empty", "", "", 0, 0),
        Affixes("x empty", "", "ab", 0, 0),
        Affixes("x a prefix of y", "ab", "abc", 2, 0),
        Affixes("y a prefix of x", "abc", "ab", 2, 0),
        Affixes("the suffix does not overlap the prefix", "aa", "a", 1, 0),
        Affixes("one character replaced", "abcd", "aXd", 1, 1),
        Affixes("a refused digit", "ab1c", "abc", 2, 1),
        Affixes("an emoji and the same emoji with a skin tone", "a👍🏽b", "a👍b", 1, 1),
        Affixes("a family emoji and a shorter one", "👨‍👩‍👧x", "👨‍👩x", 0, 1),
        Affixes("a letter with a combining mark and without", "éx", "ex", 0, 1),
        Affixes("a combining mark in the common prefix", "éa", "éb", 1, 0),
    )

    @Test
    fun theCommonPrefixAndTheSuffixThatDoesNotOverlapIt() = check(affixes, { it.label }) {
        TextDifference.affixes(graphemes(it.x), graphemes(it.y)) == Affixes(it.prefix, it.suffix)
    }

    private class Map(val label: String, val offset: Int, val x: String, val y: String, val mapped: Int)

    private val maps = listOf(
        Map("equal texts, start", 0, "abc", "abc", 0),
        Map("equal texts, end", 3, "abc", "abc", 3),
        Map("empty x, differs from the Swift tables", 0, "", "ab", 2),
        Map("in the prefix", 1, "ab1", "ab", 1),
        Map("at the end of the prefix", 2, "ab1", "ab", 2),
        Map("at the start of the suffix", 3, "ab1c", "abc", 2),
        Map("at the end, after a refused digit", 4, "ab1c", "abc", 3),
        Map("strictly inside the part that differs", 2, "abcd", "aXd", 2),
        Map("x a prefix of y, at the end of x, differs from the Swift tables", 2, "ab", "abc", 3),
        Map("a key the model added at the offset, not in the Swift tables", 2, "abd", "abcd", 3),
        Map("y a prefix of x, at the end of x", 3, "abc", "ab", 2),
        Map("after an emoji that lost its skin tone", 2, "a👍🏽b", "a👍b", 2),
        Map("before an emoji that lost its skin tone", 1, "a👍🏽b", "a👍b", 1),
        Map("after a family emoji that lost a member", 1, "👨‍👩‍👧x", "👨‍👩x", 1),
        Map("after a letter that lost its combining mark", 1, "éx", "ex", 1),
    )

    @Test
    fun anOffsetIsMappedThroughTheCommonPrefixOrSuffix() = check(maps, { it.label }) {
        TextDifference.map(it.offset, graphemes(it.x), graphemes(it.y)) == it.mapped
    }

    /** A UTF-16 offset of [text], and the grapheme offset it is in. */
    private class Conversion(val label: String, val text: String, val utf16: Int, val units: Int)

    private val toUnits = listOf(
        Conversion("empty text", "", 0, 0),
        Conversion("past the end of an empty text", "", 2, 0),
        Conversion("plain letters", "abc", 2, 2),
        Conversion("end of text", "abc", 3, 3),
        Conversion("past the end", "abc", 5, 3),
        Conversion("after an emoji with a skin tone", "a👍🏽b", 5, 2),
        Conversion("inside an emoji with a skin tone, between its code points", "a👍🏽b", 3, 1),
        Conversion("inside the surrogate pair of an emoji", "a👍🏽b", 2, 1),
        Conversion("after a family emoji joined by zero-width joiners", "👨‍👩‍👧x", 8, 1),
        Conversion("inside a family emoji", "👨‍👩‍👧x", 5, 0),
        Conversion("after a letter with a combining mark", "éx", 2, 1),
        Conversion("before the combining mark of a letter", "éx", 1, 0),
    )

    @Test
    fun aUtf16OffsetIsTheStartOfTheGraphemeItIsIn() = check(toUnits, { it.label }) {
        TextDifference.units(it.utf16, graphemes(it.text)) == it.units
    }

    private val toUtf16 = listOf(
        Conversion("empty text", "", 0, 0),
        Conversion("plain letters", "abc", 2, 2),
        Conversion("end of text", "abc", 3, 3),
        Conversion("past the end", "abc", 3, 5),
        Conversion("after an emoji with a skin tone", "a👍🏽b", 5, 2),
        Conversion("after a family emoji joined by zero-width joiners", "👨‍👩‍👧x", 8, 1),
        Conversion("after a letter with a combining mark", "éx", 2, 1),
        Conversion("before the start, not in the Swift tables", "abc", 0, -1),
    )

    @Test
    fun aGraphemeOffsetIsTheUtf16OffsetOfItsStart() = check(toUtf16, { it.label }) {
        TextDifference.utf16(it.units, graphemes(it.text)) == it.utf16
    }

    /** A selection of [x] in UTF-16 offsets, and where it is in [y]. */
    private class Selection(val label: String, val selection: TextRange, val x: String, val y: String, val mapped: TextRange)

    private val selections = listOf(
        Selection("an upper-cased key in the middle", TextRange(2), "AbC", "ABC", TextRange(2)),
        Selection("a refused key in the middle", TextRange(2), "a1b", "ab", TextRange(1)),
        Selection("a cut at the end, caret before it", TextRange(3), "abxcde", "abxcd", TextRange(3)),
        Selection("a cut at the end, caret at the end", TextRange(6), "abxcde", "abxcd", TextRange(5)),
        Selection("a caret inside the part that changed", TextRange(2), "XabY", "XABY", TextRange(3)),
        Selection("a selection over a refused key", TextRange(1, 4), "a1bc", "abc", TextRange(1, 3)),
        Selection("a selection over the part that changed", TextRange(1, 2), "abc", "aXYZc", TextRange(1, 4)),
        Selection(
            "text the model inserted at the caret comes before it, differs from the Swift tables", TextRange(2), "1234",
            "12-34", TextRange(3),
        ),
        Selection("equal texts", TextRange(1, 2), "abc", "abc", TextRange(1, 2)),
        Selection("all of the text replaced", TextRange(3), "abc", "", TextRange(0)),
        Selection("a refused key after an emoji with a skin tone", TextRange(5), "👍🏽1x", "👍🏽x", TextRange(4)),
        Selection(
            "a caret after an emoji with a skin tone, before a refused key", TextRange(4), "👍🏽x1", "👍🏽x",
            TextRange(4),
        ),
        Selection("a caret after a family emoji that the model kept", TextRange(8), "👨‍👩‍👧ab", "👨‍👩‍👧AB", TextRange(8)),
        Selection("a caret inside an emoji goes to its start", TextRange(3), "a👍🏽b", "a👍🏽B", TextRange(1)),
        Selection("a caret after a letter with a combining mark", TextRange(2), "é" + "1", "é", TextRange(2)),
        Selection("digits the model added at the caret, not in the Swift tables", TextRange(1), "5", "5.00", TextRange(4)),
        Selection("a separator the model added at the caret, not in the Swift tables", TextRange(2), "12", "12/", TextRange(3)),
        Selection("a reversed selection stays reversed, not in the Swift tables", TextRange(4, 1), "a1bc", "abc", TextRange(3, 1)),
        Selection("text added right after a selection stays outside it, not in the Swift tables", TextRange(0, 2), "ab", "abc", TextRange(0, 2)),
        Selection("text added right before a selection stays outside it, not in the Swift tables", TextRange(1, 2), "ab", "aXb", TextRange(2, 3)),
        Selection("a reversed selection with text added after it, not in the Swift tables", TextRange(2, 0), "ab", "abc", TextRange(2, 0)),
    )

    @Test
    fun eachEndOfASelectionIsMappedInUtf16Offsets() = check(selections, { it.label }) {
        TextDifference.map(it.selection, graphemes(it.x), graphemes(it.y)) == it.mapped
    }

    /**
     * Every offset and selection of every pair of texts of up to four letters over "ab". Against the order before the
     * suffix won a tie, a caret goes elsewhere only where the typed text has nothing in the part that differs, so the
     * offset is at the end of the prefix and the start of the suffix at once. A selection's end is mapped in that older
     * order, its start as a caret, and the start never comes after the end.
     */
    @Test
    fun theSuffixFirstOrderDiffersOnlyWhereTheTypedTextHasNothingInThePartThatDiffers() {
        val texts = (0..4).flatMap { length -> words(length) }
        var differing = 0
        for (x in texts) for (y in texts) {
            val xs = graphemes(x)
            val ys = graphemes(y)
            val (prefix, suffix) = TextDifference.affixes(xs, ys)
            for (offset in 0..xs.size) {
                val prefixFirst = when {
                    offset <= prefix -> offset
                    offset >= xs.size - suffix -> ys.size - (xs.size - offset)
                    else -> ys.size - suffix
                }
                val mapped = TextDifference.map(offset, xs, ys)
                if (mapped == prefixFirst) continue
                differing++
                assertTrue("\"$x\" at $offset to \"$y\"", prefix == xs.size - suffix && offset == prefix)
                assertEquals("\"$x\" at $offset to \"$y\"", ys.size - suffix, mapped)
            }
            // A selection's end lets the prefix win, its start the suffix, and the start never comes after the end.
            for (start in 0..xs.size) for (end in start + 1..xs.size) {
                val selection = TextDifference.map(TextRange(start, end), xs, ys)
                val label = "\"$x\" at $start..$end to \"$y\""
                assertTrue(label, selection.start <= selection.end)
                assertEquals(label, TextDifference.map(start, xs, ys), selection.start)
                val prefixFirstEnd = when {
                    end <= prefix -> end
                    end >= xs.size - suffix -> ys.size - (xs.size - end)
                    else -> ys.size - suffix
                }
                assertEquals(label, prefixFirstEnd, selection.end)
                assertEquals(label, TextRange(selection.end, selection.start), TextDifference.map(TextRange(end, start), xs, ys))
            }
        }
        assertTrue(differing > 0)
    }

    private fun words(length: Int): List<String> =
        if (length == 0) listOf("") else words(length - 1).flatMap { listOf(it + "a", it + "b") }

    @Test
    fun graphemesKeepEmojiSequencesAndCombiningMarksWhole() {
        assertEquals(listOf("a", "👍🏽", "b"), graphemes("a👍🏽b"))
        assertEquals(listOf("👨‍👩‍👧", "x"), graphemes("👨‍👩‍👧x"))
        assertEquals(listOf("é", "x"), graphemes("éx"))
        assertEquals(listOf("\r\n", "a"), graphemes("\r\na"))
        assertEquals(emptyList<String>(), graphemes(""))
    }

    /** Checks every row, then fails with the labels of all the rows that did not hold. */
    private fun <T> check(rows: List<T>, label: (T) -> String, holds: (T) -> Boolean) {
        val failed = rows.filterNot(holds).map(label)
        assertTrue("Rows that did not hold: $failed", failed.isEmpty())
    }
}
