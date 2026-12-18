package com.adamessenmacher.oahu.compose

import androidx.compose.ui.text.TextRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * The text functions behind the caret of a bound text field, and behind a key typed after the model changed, as tables
 * of cases: each row is a label, the inputs and what is expected. Offsets and lengths count graphemes unless a table
 * says UTF-16, so the rows with emoji and combining marks check that no replacement and no offset splits one. The rows
 * are those of the Swift package's `TextDifferenceTests`: its `affixes`, `maps`, `toCharacters`, `toUTF16`,
 * `selections` and `rebases` tables, with the texts split by [graphemes] on each SDK the tests run on. The
 * `insertions` and `carried` tables, and rows marked "not in the Swift tables", are added here. As in the
 * Swift tables, the common suffix wins a tie for a caret and a selection's start, and the common prefix for a
 * selection's end. The Swift tables also have rows for a refused edit inside a run of equal characters, which Compose
 * does not need, as it restores the selection from before a refused edit.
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
        Map("empty x, the added text comes before the offset", 0, "", "ab", 2),
        Map("in the prefix", 1, "ab1", "ab", 1),
        Map("at the end of the prefix", 2, "ab1", "ab", 2),
        Map("at the start of the suffix", 3, "ab1c", "abc", 2),
        Map("at the end, after a refused digit", 4, "ab1c", "abc", 3),
        Map("strictly inside the part that differs", 2, "abcd", "aXd", 2),
        Map("x a prefix of y, at the end of x", 2, "ab", "abc", 3),
        Map("a key the model added at the offset", 2, "abd", "abcd", 3),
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
        Selection("text the model inserted at the caret comes before it", TextRange(2), "1234", "12-34", TextRange(3)),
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
        Selection("text added right after a selection stays outside it", TextRange(0, 2), "ab", "abc", TextRange(0, 2)),
        Selection("text added right before a selection stays outside it", TextRange(1, 2), "ab", "aXb", TextRange(2, 3)),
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

    /** Where [y] only adds text to [x], the offsets of [x] it may have been added at, from [first] to [last]. */
    private class Insertions(val label: String, val x: String, val y: String, val first: Int?, val last: Int?)

    private val insertions = listOf(
        Insertions("text added at the end", "ab", "abc", 2, 2),
        Insertions("text added at the start", "ab", "xab", 0, 0),
        Insertions("text added to an empty text", "", "$", 0, 0),
        Insertions("a letter added in a run of equal letters", "bok", "book", 1, 2),
        Insertions("equal texts", "ab", "ab", null, null),
        Insertions("a shorter text", "abc", "ab", null, null),
        Insertions("a text that replaces some of the other", "ab", "aXYc", null, null),
        Insertions("an emoji added after an emoji", "a👍🏽", "a👍🏽👍🏽", 1, 2),
    )

    @Test
    fun theOffsetsAnAddedTextMayHaveBeenAddedAt() = check(insertions, { it.label }) {
        TextDifference.insertions(graphemes(it.x), graphemes(it.y)) == it.first?.let { first -> first..it.last!! }
    }

    /** The held text, what the edit made of it, the model's value, and the text the change makes of that value. */
    private class Rebase(val label: String, val base: String, val typed: String, val model: String, val rebased: String?)

    /** The rows of the Swift package's `rebases` table: null where there is no change, or it has no place. */
    private val rebases = listOf(
        Rebase("a key after a refused digit", "ab1", "ab1c", "ab", "abc"),
        Rebase("a key after an upper-cased one", "a", "ab", "A", "Ab"),
        Rebase("a third key, upper case", "ab", "abc", "AB", "ABc"),
        Rebase("a backspace inside the part that differs", "ab", "a", "AB", null),
        Rebase("an insertion inside the part that differs", "ab", "axb", "AB", null),
        Rebase("a backspace of the refused digit", "ab1", "ab", "ab", "ab"),
        Rebase("a deletion ending at the part that differs", "ab1", "a1", "ab", "a"),
        Rebase("a paste over a selection before it", "abcd1", "axyd1", "abcd", "axyd"),
        Rebase("a model that changed by itself", "ab1", "ab1c", "zab", "zabc"),
        Rebase("no change", "abc", "abc", "ABC", null),
        Rebase("a model equal to the held text", "ab", "abc", "ab", "abc"),
        Rebase("an empty held text", "", "a", "X", null),
        Rebase("all of the held text deleted", "ab1", "", "ab", ""),
        Rebase("a model that the held text is a prefix of", "ab", "abx", "abc", null),
        Rebase("a key that brings a refused backspace back to the model's value", "ab", "abc", "abc", null),
        Rebase("a clear of a held prefix of the model", "ab", "", "abc", null),
        Rebase("a second backspace during the hold of a refused one", "ab", "a", "abc", null),
        Rebase("a key into an empty held text the model prefixed", "", "5", "$", null),
        Rebase("a key away from where the model only added text", "1234", "12345", "1,234", "1,2345"),
        Rebase("a held text that the model is a prefix of", "abc", "abcd", "ab", "abd"),
        Rebase("a key after an emoji the model refused", "a👍🏽", "a👍🏽b", "a", "ab"),
        Rebase("a key after an emoji whose skin tone the model dropped", "a👍🏽", "a👍🏽x", "a👍", "a👍x"),
        Rebase("a key before an emoji whose skin tone the model dropped", "x👍🏽y", "xz👍🏽y", "x👍y", "xz👍y"),
        Rebase("a key after a family emoji the model shortened", "👨‍👩‍👧", "👨‍👩‍👧!", "👨‍👩", "👨‍👩!"),
        Rebase(
            "a key after a refused digit following a combining mark", "cafe\u0301" + "1", "cafe\u0301" + "1!",
            "cafe\u0301", "cafe\u0301!",
        ),
        Rebase("a combining mark that makes a new character of one the model changed", "ab", "ab\u0301", "aB", "ab\u0301"),
        Rebase("a key in a run of equal characters the model added to", "bok", "bxok", "book", null),
        Rebase("a second backspace during the hold of a refused one at the end", "50", "5", "50%", null),
        Rebase("a clear of a held text the model added to", "50", "", "50%", null),
        Rebase("a key typed after the model changed, not in the Swift tables", "ab", "abc", "zz", "zzc"),
        Rebase("a backspace inside a text the model replaced, not in the Swift tables", "Hello", "Hell", "Goodbye world", null),
    )

    @Test
    fun theUsersChangeIsMadeToTheModelsValue() = check(rebases, { it.label }) {
        TextDifference.rebase(graphemes(it.typed), graphemes(it.base), graphemes(it.model)) == it.rebased
    }

    /**
     * The selection an edit of [base] left in [typed], in UTF-16 offsets, carried by the caret rule into the text the
     * edit makes of [model]: the selection the same edit would have left had it been made to the model's value.
     */
    private class Carried(
        val label: String,
        val base: String,
        val typed: String,
        val selection: TextRange,
        val model: String,
        val rebased: String,
        val carried: TextRange,
    )

    private val carried = listOf(
        Carried("a key at the end", "ab", "abc", TextRange(3), "zz", "zzc", TextRange(3)),
        Carried("a key at the start", "ab", "cab", TextRange(1), "abz", "cabz", TextRange(1)),
        Carried("a backspace", "abc", "ab", TextRange(2), "Zabc", "Zab", TextRange(3)),
        Carried("a forward delete", "abc", "bc", TextRange(0), "abcZ", "bcZ", TextRange(0)),
        Carried("a key over a selection", "abcd", "axd", TextRange(2), "abcdZ", "axdZ", TextRange(2)),
        Carried("an emoji after an emoji the model changed", "a👍🏽", "a👍🏽👍🏽", TextRange(9), "a👍", "a👍👍🏽", TextRange(7)),
        Carried("a key in a run of equal letters", "ab", "abb", TextRange(2), "Zab", "Zabb", TextRange(3)),
        Carried("a backspace in a run of equal letters", "aab", "ab", TextRange(0), "aabZ", "abZ", TextRange(0)),
        Carried("a key that leaves the caret before it", "ab", "abc", TextRange(2), "zz", "zzc", TextRange(2)),
        Carried(
            "a caret set inside the part the model replaced goes to the end of what replaced it", "ab", "abc",
            TextRange(1), "zzzz", "zzzzc", TextRange(4),
        ),
        Carried("a regional indicator that joins the model's into a flag", "ab", "🇺ab", TextRange(2), "🇸b", "🇺🇸b", TextRange(4)),
        Carried("a range stays a range", "abcd", "abxcd", TextRange(2, 3), "abcdZ", "abxcdZ", TextRange(2, 3)),
    )

    @Test
    fun theSelectionAnEditLeftIsCarriedIntoTheModelsValue() = check(carried, { it.label }) {
        val rebased = TextDifference.rebase(graphemes(it.typed), graphemes(it.base), graphemes(it.model))
        rebased == it.rebased &&
            TextDifference.map(it.selection, graphemes(it.typed), graphemes(rebased)) == it.carried
    }

    /**
     * For random held texts, edits of them and selections at grapheme boundaries, with the model's value equal to the
     * held text, the edit is made into itself and the selection is carried to itself.
     */
    @Test
    fun withAnUnchangedModelTheEditAndItsSelectionAreKept() {
        val random = java.util.Random(890)
        val alphabet = listOf("a", "b", "👍🏽", "e\u0301")
        fun text() = (0 until random.nextInt(6)).joinToString("") { alphabet[random.nextInt(alphabet.size)] }
        val failures = mutableListOf<String>()
        repeat(2000) {
            val base = text()
            val typed = text()
            if (typed == base) return@repeat
            val units = graphemes(typed)
            val ends = List(2) { TextDifference.utf16(random.nextInt(units.size + 1), units) }
            val selection = TextRange(ends[0], ends[1])
            val rebased = TextDifference.rebase(units, graphemes(base), graphemes(base))
            val mapped = rebased?.let { TextDifference.map(selection, units, graphemes(it)) }
            if (rebased != typed || mapped != selection) failures += "\"$base\" to \"$typed\" at $selection: $rebased, $mapped"
        }
        assertTrue("${failures.size} cases, first ${failures.take(5)}", failures.isEmpty())
    }

    /**
     * For every held text and model value of up to four letters over "ab", a typed text equal to the model's value,
     * or empty, is made into itself or into nothing, never into another text: a key that brings the field back to the
     * model's value and a clear are never made into something else.
     */
    @Test
    fun aTextEqualToTheModelsValueOrEmptyIsMadeIntoItselfOrNothing() {
        val texts = (0..4).flatMap { length -> words(length) }
        val failures = mutableListOf<String>()
        for (base in texts) for (model in texts) {
            if (model == base) continue
            for (typed in listOf(model, "")) {
                val rebased = TextDifference.rebase(graphemes(typed), graphemes(base), graphemes(model)) ?: continue
                if (rebased != typed) failures += "B \"$base\" M \"$model\" T \"$typed\" gives \"$rebased\""
            }
        }
        assertTrue("${failures.size} cases, first ${failures.take(5)}", failures.isEmpty())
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
