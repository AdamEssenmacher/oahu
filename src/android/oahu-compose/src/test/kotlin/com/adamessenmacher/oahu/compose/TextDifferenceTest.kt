package com.adamessenmacher.oahu.compose

import androidx.compose.ui.text.TextRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * The text functions behind the caret of a bound text field, and behind an edit made after the model changed, as
 * tables of cases: each row is a label, the inputs and what is expected. Offsets and lengths count graphemes unless a
 * table says UTF-16, so the rows with emoji and combining marks check that no replacement and no offset splits one.
 * The `affixes`, `maps`, `toUnits`, `toUtf16` and `selections` rows are those of the Swift package's
 * `TextDifferenceTests` (its `affixes`, `maps`, `toCharacters`, `toUTF16` and `selections` tables), with the texts
 * split by [graphemes] on each SDK the tests run on. Rows marked "not in the Swift tables" are added here, and so are
 * the `places` and `carries` tables, as Compose takes an edit from the field's change list. As in the Swift tables,
 * the common suffix wins a tie for a caret and a selection's start, and the common prefix for a selection's end. The
 * Swift tables also have rows for a refused edit inside a run of equal characters, which Compose does not need, as it
 * restores the selection from before a refused edit.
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

    /**
     * The model changed [base] to [model], and the user replaced the UTF-16 range [start] to [end] of [base] with [r]:
     * the text that change makes of [model], or null where it has no place and the model's value wins.
     */
    private class Place(
        val label: String,
        val base: String,
        val model: String,
        val start: Int,
        val end: Int,
        val r: String,
        val placed: String?,
    )

    private val places = listOf(
        Place("a key at the end after the model replaced the text", "ab", "zz", 2, 2, "c", "zzc"),
        Place("a key at the end after the model added text at the start", "ab", "xab", 2, 2, "c", "xabc"),
        Place("a key at the start after the model added text at the end", "ab", "abz", 0, 0, "c", "cabz"),
        Place("a key in text the model did not change", "abcd", "Abcd", 2, 2, "y", "Abycd"),
        Place("a backspace after the model added text at the start", "abc", "Zabc", 2, 3, "", "Zab"),
        Place("a forward delete after the model added text at the end", "abc", "abcZ", 0, 1, "", "bcZ"),
        Place("a key over a selection", "abcd", "abcdZ", 1, 3, "x", "axdZ"),
        Place("a paste", "ab", "zz", 2, 2, "xyz", "zzxyz"),
        Place("an emoji", "ab", "Zab", 2, 2, "👍🏽", "Zab👍🏽"),
        Place("a key before an emoji whose skin tone the model dropped", "a👍🏽b", "a👍b", 1, 1, "x", "ax👍b"),
        Place("a key the model will cut", "ab", "wxyz", 0, 0, "c", "cwxyz"),
        Place("a row added back with other text", "A1", "fresh", 2, 2, "3", "fresh3"),
        Place("a key in a run of equal letters", "ab", "Zab", 1, 1, "b", "Zabb"),
        Place("a backspace in a run of equal letters", "aab", "aabZ", 0, 1, "", "abZ"),
        Place("a backspace of the first of two equal letters, raf:ba37047b04", "aab", "aZb", 0, 1, "", "Zb"),
        Place("a key before text the model added, raf:e44ddd8c9b", "ab", "abZ", 1, 1, "b", "abbZ"),
        Place("a key at the start of the part the model changed, raf:e44ddd8c9b", "aXa", "bXa", 0, 0, "a", "abXa"),
        Place("a key over a selection the model changed, raf:5f7d2b546b", "abcd", "aXYZd", 1, 3, "q", null),
        Place("a backspace inside the part the model changed", "Hello", "Goodbye world", 4, 5, "", null),
        Place("a key where the model only added text", "ab", "abc", 2, 2, "c", null),
        Place("a row added back with text added where the key goes", "A1", "A1 fresh", 2, 2, "3", null),
        Place("a key at the start of a run the model added to", "bok", "book", 1, 1, "x", null),
        Place("a key at the end of a run the model added to", "bok", "book", 2, 2, "x", null),
        Place("a deletion of a letter the model deleted one of", "aa", "a", 0, 1, "", null),
        Place("a backspace of a letter the model deleted", "abx", "ab", 2, 3, "", null),
        Place("a key at the start of a text the model shortened", "aa", "a", 0, 0, "x", "xa"),
        Place("a key at the end of a text the model shortened", "aa", "a", 2, 2, "x", "ax"),
        Place("a key inside a text the model shortened", "aa", "a", 1, 1, "x", null),
        Place("a regional indicator that joins the model's into a flag", "ab", "🇸b", 0, 0, "🇺", null),
        Place("a combining mark right after the part the model changed", "ab", "ze", 2, 2, "\u0301", null),
        Place("a combining mark on text the model did not change", "abc", "Zbc", 3, 3, "\u0301", "Zbc\u0301"),
        Place("an end inside a grapheme of the shown text", "a👍🏽", "Za👍🏽", 2, 2, "x", null),
    )

    @Test
    fun aChangeInTextTheModelDidNotChangeIsMadeToTheModelsValue() = check(places, { it.label }) {
        place(it.base, it.model, it.start, it.end, it.r)?.text == it.placed
    }

    /** [TextDifference.place] with the selections a key leaves: the replaced range before it and a caret after it. */
    private fun place(base: String, model: String, start: Int, end: Int, r: String) =
        TextDifference.place(base, model, start, end, r, TextRange(start, end), TextRange(start + r.length))

    /**
     * As [Place], with the selection from before the edit, of [base], and the one it left in the typed text, in UTF-16,
     * and where each is carried, or null for both where the model's value wins.
     */
    private class Carry(
        val label: String,
        val base: String,
        val model: String,
        val start: Int,
        val end: Int,
        val r: String,
        val before: TextRange,
        val after: TextRange,
        val carriedBefore: TextRange?,
        val carriedAfter: TextRange?,
    )

    private val carries = listOf(
        Carry("a key at the end", "ab", "zz", 2, 2, "c", TextRange(2), TextRange(3), TextRange(2), TextRange(3)),
        Carry("a key that leaves the caret before it", "ab", "zz", 2, 2, "c", TextRange(2), TextRange(2), TextRange(2), TextRange(2)),
        Carry("a caret set inside the part the model changed", "ab", "zzzz", 2, 2, "c", TextRange(2), TextRange(1), null, null),
        Carry("a key in a run of equal letters", "ab", "Zab", 1, 1, "b", TextRange(1), TextRange(2), TextRange(2), TextRange(3)),
        Carry("a backspace in a run of equal letters", "aab", "aabZ", 0, 1, "", TextRange(1), TextRange(0), TextRange(1), TextRange(0)),
        Carry("a backspace of the first of two equal letters", "aab", "aZb", 0, 1, "", TextRange(1), TextRange(0), TextRange(1), TextRange(0)),
        Carry("a key before text the model added", "ab", "abZ", 1, 1, "b", TextRange(1), TextRange(2), TextRange(1), TextRange(2)),
        Carry("a key at the start of the part the model changed", "aXa", "bXa", 0, 0, "a", TextRange(0), TextRange(1), TextRange(0), TextRange(1)),
        Carry("an emoji after text the model added", "ab", "Zab", 2, 2, "👍🏽", TextRange(2), TextRange(6), TextRange(3), TextRange(7)),
        Carry("a range stays a range", "abcd", "abcdZ", 2, 2, "x", TextRange(2), TextRange(2, 3), TextRange(2), TextRange(2, 3)),
        Carry("a reversed range stays reversed", "ab", "abZ", 0, 0, "xy", TextRange(0), TextRange(2, 0), TextRange(0), TextRange(2, 0)),
        Carry(
            "a backspace after text the model added, raf:7d1c904215 and the mirror of raf:b93a656826", "ab", "aZb", 1, 2,
            "", TextRange(2), TextRange(1), TextRange(3), TextRange(2),
        ),
        Carry(
            "a backspace before text the model added, raf:b93a656826", "ab", "aZb", 0, 1, "", TextRange(1), TextRange(0),
            TextRange(1), TextRange(0),
        ),
        Carry("a key after text the model added", "ab", "aZb", 2, 2, "c", TextRange(2), TextRange(3), TextRange(3), TextRange(4)),
        Carry("a key before text the model added", "ab", "aZb", 0, 0, "c", TextRange(0), TextRange(1), TextRange(0), TextRange(1)),
        Carry(
            "a selection after the edit that ends where the model added text, raf:cbf844b5d6", "abc", "aZbc", 3, 3, "x",
            TextRange(3), TextRange(0, 1), null, null,
        ),
        Carry(
            "a selection before the edit that starts where the model added text, raf:cbf844b5d6", "abc", "aZbc", 0, 0,
            "x", TextRange(0), TextRange(2, 3), null, null,
        ),
        Carry(
            "a selection that ends inside the part the model replaced", "abcd", "aXYZd", 4, 4, "x", TextRange(4),
            TextRange(0, 2), null, null,
        ),
        Carry(
            "a selection from before the edit that ends where the model added text", "abc", "aZbc", 3, 3, "x",
            TextRange(0, 1), TextRange(4), null, null,
        ),
        Carry(
            "a selection that holds the whole of the part the model replaced", "abcd", "aXYZd", 4, 4, "x", TextRange(4),
            TextRange(0, 5), TextRange(5), TextRange(0, 6),
        ),
        Carry(
            "a selection from before the edit that holds the whole of the part", "abcd", "aXYZd", 4, 4, "x",
            TextRange(0, 4), TextRange(5), TextRange(0, 5), TextRange(6),
        ),
    )

    @Test
    fun eachSelectionIsCarriedByTheLengthsOrTheModelsValueWins() = check(carries, { it.label }) {
        val placed = TextDifference.place(it.base, it.model, it.start, it.end, it.r, it.before, it.after)
        placed?.selectionBefore == it.carriedBefore && placed?.selectionAfter == it.carriedAfter
    }

    /** Random texts over letters, an emoji, a letter with a combining mark and regional indicators. */
    private class Changes(seed: Long) {
        val random = java.util.Random(seed)
        private val alphabet = listOf("a", "b", "👍🏽", "e\u0301", "🇺", "🇸")

        fun text() = (0 until random.nextInt(6)).joinToString("") { alphabet[random.nextInt(alphabet.size)] }

        fun replacement() = if (random.nextInt(4) == 0) "\u0301" else text()

        /** A UTF-16 range of [text] between graphemes, as [start] to [end]. */
        fun range(text: String): Pair<Int, Int> {
            val units = graphemes(text)
            val ends = List(2) { random.nextInt(units.size + 1) }.sorted()
            return TextDifference.utf16(ends[0], units) to TextDifference.utf16(ends[1], units)
        }

        /** A selection of [text] between graphemes, sometimes reversed. */
        fun selection(text: String): TextRange {
            val units = graphemes(text)
            return TextRange(
                TextDifference.utf16(random.nextInt(units.size + 1), units),
                TextDifference.utf16(random.nextInt(units.size + 1), units),
            )
        }

        /** A selection with both ends from [from] to [to], sometimes reversed. */
        fun within(from: Int, to: Int) = TextRange(from + random.nextInt(to - from + 1), from + random.nextInt(to - from + 1))
    }

    /** The part of [base] the model may have changed in [model], in UTF-16, and whether the model only added text. */
    private class Part(val from: Int, val to: Int, val onlyAdded: Boolean)

    private fun part(base: String, model: String): Part {
        val b = graphemes(base)
        val m = graphemes(model)
        val shorter = minOf(b.size, m.size)
        val prefix = (0..shorter).last { b.subList(0, it) == m.subList(0, it) }
        val suffix = (0..shorter).last { b.subList(b.size - it, b.size) == m.subList(m.size - it, m.size) }
        val overlap = maxOf(0, prefix + suffix - shorter)
        val from = TextDifference.utf16(prefix - overlap, b)
        val to = TextDifference.utf16(b.size - (suffix - overlap), b)
        return Part(from, to, m.size > b.size && prefix + suffix >= b.size)
    }

    /** For random texts and changes, putting the replaced range of the shown text back in place of the change gives the model's value. */
    @Test
    fun aChangeMadeToTheModelsValueIsUndoneByPuttingTheReplacedTextBack() {
        val changes = Changes(9051)
        val failures = mutableListOf<String>()
        var placed = 0
        repeat(5000) {
            val base = changes.text()
            val model = changes.text()
            if (model == base) return@repeat
            val (start, end) = changes.range(base)
            val r = changes.replacement()
            val result = place(base, model, start, end, r) ?: return@repeat
            placed++
            val back = result.text.substring(0, result.at) + base.substring(start, end) +
                result.text.substring(result.at + r.length)
            if (back != model) failures += "\"$base\" to \"$model\", $start..$end with \"$r\": \"${result.text}\""
        }
        assertTrue("${failures.size} cases, first ${failures.take(5)}", failures.isEmpty())
        assertTrue(placed > 0)
    }

    /**
     * For random texts and changes, a change made to the model's value lies wholly in the shown text's sure prefix, up
     * to p, or its sure suffix, from n - s, as [TextDifference.place] defines them.
     */
    @Test
    fun aChangeMadeToTheModelsValueLiesInTextTheModelSurelyDidNotChange() {
        val changes = Changes(9052)
        val failures = mutableListOf<String>()
        var placed = 0
        var refused = 0
        repeat(5000) {
            val base = changes.text()
            val model = changes.text()
            if (model == base) return@repeat
            val (start, end) = changes.range(base)
            if (place(base, model, start, end, changes.replacement()) == null) {
                refused++
                return@repeat
            }
            placed++
            val part = part(base, model)
            if (end > part.from && start < part.to) failures += "\"$base\" to \"$model\", $start..$end"
        }
        assertTrue("${failures.size} cases, first ${failures.take(5)}", failures.isEmpty())
        assertTrue(placed > 0 && refused > 0)
    }

    /**
     * For random texts and changes, a selection that lies within the change's own text, in the shown text or in the
     * typed text, keeps its place in that text once carried, on either side of the model's part.
     */
    @Test
    fun aSelectionWithinTheChangesOwnTextKeepsItsPlaceInIt() {
        val changes = Changes(9053)
        val failures = mutableListOf<String>()
        var placedBefore = 0
        var placedAfter = 0
        repeat(5000) {
            val base = changes.text()
            val model = changes.text()
            if (model == base) return@repeat
            val (start, end) = changes.range(base)
            val r = changes.replacement()
            if (place(base, model, start, end, r) == null) return@repeat
            val before = changes.within(start, end)
            val after = changes.within(start, start + r.length)
            val result = TextDifference.place(base, model, start, end, r, before, after)
            val label = "\"$base\" to \"$model\", $start..$end with \"$r\", $before and $after"
            if (result == null) {
                failures += "$label: no place"
                return@repeat
            }
            if (result.before) placedBefore++ else placedAfter++
            val baseAt = result.at - start
            val keptBefore = TextRange(before.start + baseAt, before.end + baseAt)
            val keptAfter = TextRange(after.start - start + result.at, after.end - start + result.at)
            if (result.selectionBefore != keptBefore || result.selectionAfter != keptAfter) {
                failures += "$label: ${result.selectionBefore} and ${result.selectionAfter}"
            }
        }
        assertTrue("${failures.size} cases, first ${failures.take(5)}", failures.isEmpty())
        assertTrue("$placedBefore before, $placedAfter after", placedBefore > 0 && placedAfter > 0)
    }

    /**
     * For random texts, changes and selections, each carried selection holds the same text as the range it came from,
     * or, where that range held the whole of the model's part, that text with the model's part in its place, and never
     * a piece of the model's part. Cases are met where a selection lies within the change, where its ends are each
     * carried by themselves, and where an end has no place inside a part the model replaced or where it only added.
     */
    @Test
    fun aCarriedSelectionHoldsTheTextItHeldOrTheModelsWholePart() {
        val changes = Changes(9054)
        val failures = mutableListOf<String>()
        var within = 0
        var apart = 0
        var refusedReplaced = 0
        var refusedAdded = 0
        repeat(20000) {
            val base = changes.text()
            val model = changes.text()
            if (model == base) return@repeat
            val (start, end) = changes.range(base)
            val r = changes.replacement()
            val typed = base.substring(0, start) + r + base.substring(end)
            val placedAlone = place(base, model, start, end, r) ?: return@repeat
            val before = if (changes.random.nextBoolean()) changes.within(start, end) else changes.selection(base)
            val after = if (changes.random.nextBoolean()) changes.within(start, start + r.length) else changes.selection(typed)
            val part = part(base, model)
            val result = TextDifference.place(base, model, start, end, r, before, after)
            if (result == null) {
                if (part.onlyAdded) refusedAdded++ else refusedReplaced++
                return@repeat
            }
            val inEdit = before.min >= start && before.max <= end && after.min >= start && after.max <= start + r.length
            if (inEdit) within++ else apart++
            val shift = model.length - base.length
            val grown = if (placedAlone.before) r.length - (end - start) else 0
            val label = "\"$base\" to \"$model\", $start..$end with \"$r\", $before and $after"
            fun holds(from: String, range: TextRange, fromPart: IntRange, to: String, carried: TextRange, toPart: IntRange) {
                val held = from.substring(range.min, range.max)
                val now = to.substring(carried.min, carried.max)
                val whole = range.min <= fromPart.first && range.max >= fromPart.last
                val withPart = if (!whole) null else from.substring(range.min, fromPart.first) +
                    to.substring(toPart.first, toPart.last) + from.substring(fromPart.last, range.max)
                val piece = carried.min < toPart.last && carried.max > toPart.first &&
                    !(carried.min <= toPart.first && carried.max >= toPart.last)
                if (piece || (now != held && !(whole && now == withPart))) failures += "$label: $range to $carried"
            }
            holds(base, before, part.from..part.to, model, result.selectionBefore, part.from..part.to + shift)
            val typedPart = part.from + grown..part.to + grown
            holds(typed, after, typedPart, result.text, result.selectionAfter, typedPart.first..typedPart.last + shift)
        }
        assertTrue("${failures.size} cases, first ${failures.take(5)}", failures.isEmpty())
        assertTrue(
            "$within within, $apart apart, $refusedReplaced refused in a replaced part, $refusedAdded where only added",
            within > 0 && apart > 0 && refusedReplaced > 0 && refusedAdded > 0,
        )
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
