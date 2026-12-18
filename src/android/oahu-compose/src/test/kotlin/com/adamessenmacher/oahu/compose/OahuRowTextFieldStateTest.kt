package com.adamessenmacher.oahu.compose

import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import androidx.activity.ComponentActivity
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.input.clearText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.requestFocus
import androidx.compose.ui.text.TextRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertSame
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

private data class Answer(val key: String, val text: String)

/**
 * Stands in for a generated model with a keyed list of answers and a method that replaces an answer's text: the method
 * replaces the row before it returns, as on Android, and a refusal writes nothing.
 */
private class Answers(vararg rows: Answer, var rule: (current: String, proposed: String) -> String = { _, p -> p }) {
    var rows: List<Answer> by mutableStateOf(rows.toList())
    val proposals = mutableListOf<Pair<String, String>>()

    fun setText(key: String, text: String) {
        proposals += key to text
        val row = rows.firstOrNull { it.key == key } ?: return
        val next = rule(row.text, text)
        if (next != row.text) change(key, next)
    }

    fun text(key: String): String? = rows.firstOrNull { it.key == key }?.text

    /** A change the model makes on its own. */
    fun change(key: String, text: String) {
        rows = rows.map { if (it.key == key) it.copy(text = text) else it }
    }

    fun proposalsFor(key: String) = proposals.filter { it.first == key }.map { it.second }
}

private val upper = { _: String, p: String -> p.uppercase() }
private val refuseAll = { c: String, _: String -> c }

/** A row of a union, whose text is the title of a header and the text of a card. */
private sealed class Item(val key: String) {
    class Header(key: String, val title: String) : Item(key)
    class Card(key: String, val text: String) : Item(key)
}

/**
 * A field bound to a row of a keyed list, driven as an input method drives it, through the [InputConnection] the
 * field's view creates, as in [OahuTextFieldStateTest]. Each call runs on its own idle turn of the UI thread.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class OahuRowTextFieldStateTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    /** The state each composed row field took, by the tag of its field, as of the last composition. */
    private val fields = mutableMapOf<String, OahuTextFieldState>()
    private lateinit var input: InputConnection

    @Composable
    private fun AnswerField(model: Answers, answer: Answer, tag: String = answer.key) {
        val text = rememberOahuTextFieldState(answer, { model.rows }, { it.key }, { it.text }) {
            model.setText(answer.key, it)
        }
        SideEffect { fields[tag] = text }
        BasicTextField(text.state, Modifier.testTag(tag), inputTransformation = text.inputTransformation)
    }

    private fun showLazy(model: Answers) = ui.setContent {
        LazyColumn { items(model.rows, key = { it.key }) { AnswerField(model, it) } }
    }

    /**
     * Focuses the field by its semantics, not by a tap: after taps on two fields, the dismissal of the magnifier a tap
     * shows throws under Robolectric on API level 36.
     */
    private fun focus(tag: String) {
        ui.onNodeWithTag(tag).requestFocus()
        reconnect()
    }

    /** The input connection the keyboard gets for the focused field. */
    private fun reconnect() = ui.runOnIdle {
        input = checkNotNull(composeView(ui.activity.window.decorView).onCreateInputConnection(EditorInfo()))
    }

    private fun composeView(view: View): View {
        if (view.javaClass.name.endsWith("AndroidComposeView")) return view
        if (view is ViewGroup) for (index in 0 until view.childCount) {
            runCatching { return composeView(view.getChildAt(index)) }
        }
        error("No Compose view")
    }

    private fun type(vararg texts: String) = texts.forEach { text -> ui.runOnIdle { input.commitText(text, 1) } }

    private fun select(start: Int, end: Int = start) = ui.runOnIdle { input.setSelection(start, end) }

    private fun field(tag: String) = ui.runOnIdle { checkNotNull(fields[tag]) }

    private fun assertShows(tag: String, text: String, selection: TextRange) = ui.runOnIdle {
        val field = checkNotNull(fields[tag])
        assertEquals(text, field.state.text.toString())
        assertEquals(selection, field.state.selection)
    }

    /** The row found by key gives the settled text inside the call that proposed it, before any composition. */
    @Test
    fun aKeyShowsTheSettledTextInTheSameCall() {
        val model = Answers(Answer("a", ""), Answer("b", ""), rule = upper)
        showLazy(model)
        focus("a")
        ui.runOnIdle {
            input.commitText("x", 1)
            assertEquals("X", fields.getValue("a").state.text.toString())
            assertEquals("X", model.text("a"))
        }
        assertEquals(listOf("a" to "x"), model.proposals)
    }

    @Test
    fun twoKeysInOneTurnAreBothKept() {
        val model = Answers(Answer("a", ""))
        showLazy(model)
        focus("a")
        ui.runOnIdle {
            input.commitText("x", 1)
            input.commitText("y", 1)
        }
        assertShows("a", "xy", TextRange(2))
        assertEquals("xy", model.text("a"))
        assertEquals(listOf("a" to "x", "a" to "xy"), model.proposals)
    }

    @Test
    fun anUpperCasedEditIsShownUpperCasedWithTheCaretAfterTheKey() {
        val model = Answers(Answer("a", ""), rule = upper)
        showLazy(model)
        focus("a")
        type("a", "b")
        select(1)
        type("x")
        assertShows("a", "AXB", TextRange(2))
        assertEquals(listOf("a", "Ab", "AxB"), model.proposalsFor("a"))
    }

    @Test
    fun aRefusedKeyKeepsTheCaretRule() {
        val model = Answers(Answer("a", "abc"), rule = refuseAll)
        showLazy(model)
        focus("a")
        select(1)
        type("b")
        assertShows("a", "abc", TextRange(2))
        type("x")
        assertShows("a", "abc", TextRange(2))
        assertEquals(listOf("abbc", "abxc"), model.proposalsFor("a"))
    }

    @Test
    fun theFocusedRowMovingWhileTypingKeepsTheFocusAndTheKeys() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"), Answer("c", "C"))
        showLazy(model)
        focus("b")
        type("1")
        val kept = field("b")
        ui.runOnIdle { model.rows = listOf(model.rows[1], model.rows[2], model.rows[0]) }
        ui.onNodeWithTag("b").assertIsFocused()
        ui.runOnIdle { assertSame(kept, fields["b"]) }
        type("2")
        ui.runOnIdle { model.rows = model.rows.reversed() }
        ui.onNodeWithTag("b").assertIsFocused()
        type("3")
        assertShows("b", "B123", TextRange(4))
        assertEquals("B123", model.text("b"))
        assertEquals(listOf("b" to "B1", "b" to "B12", "b" to "B123"), model.proposals)
        assertShows("a", "A", TextRange(1))
        assertShows("c", "C", TextRange(1))
    }

    @Test
    fun aCompositionSurvivesTheFocusedRowMoving() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        showLazy(model)
        focus("b")
        select(1)
        ui.runOnIdle { input.setComposingText("n", 1) }
        val kept = field("b")
        ui.runOnIdle { model.rows = model.rows.reversed() }
        ui.onNodeWithTag("b").assertIsFocused()
        ui.runOnIdle {
            assertSame(kept, fields["b"])
            assertEquals("Bn", kept.state.text.toString())
            assertEquals(TextRange(1, 2), kept.state.composition)
        }
        ui.runOnIdle { input.commitText("m", 1) }
        ui.runOnIdle { assertEquals(null, kept.state.composition) }
        assertShows("b", "Bm", TextRange(2))
        assertEquals(listOf("b" to "Bn", "b" to "Bm"), model.proposals)
        assertShows("a", "A", TextRange(1))
    }

    /** Without keys a position keeps its field, and the row now there gets a state of its own, with no history. */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun rowsThatReverseInAColumnWithoutKeysEachGetTheirOwnState() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        ui.setContent {
            Column { model.rows.forEachIndexed { index, answer -> AnswerField(model, answer, "field$index") } }
        }
        focus("field0")
        type("1")
        val first = field("field0")
        ui.runOnIdle { model.rows = model.rows.reversed() }
        ui.runOnIdle { assertNotSame(first, fields["field0"]) }
        assertShows("field0", "B", TextRange(1))
        assertShows("field1", "A1", TextRange(2))
        ui.runOnIdle { assertEquals(false, fields.getValue("field0").state.undoState.canUndo) }
        ui.onNodeWithTag("field0").assertIsFocused()
        reconnect()
        type("2")
        assertShows("field0", "B2", TextRange(2))
        assertEquals(listOf("a" to "A1", "b" to "B2"), model.proposals)
    }

    /**
     * The screen keeps the field composed for the row after the list drops it, with the row as it last found it, as a
     * screen may for a moment.
     */
    @Test
    fun aFocusedRowDeletedMidTypingSendsNothingMoreAndKeepsItsText() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        var last = model.rows[0]
        ui.setContent { AnswerField(model, model.rows.firstOrNull { it.key == "a" }?.also { last = it } ?: last) }
        focus("a")
        type("1")
        ui.runOnIdle { model.rows = model.rows.drop(1) }
        assertShows("a", "A1", TextRange(2))
        type("2")
        assertShows("a", "A1", TextRange(2))
        ui.runOnIdle { fields.getValue("a").state.clearText() }
        assertShows("a", "A1", TextRange(2))
        // A row the list gains later with the key shows its own text, and gets nothing of what was typed.
        ui.runOnIdle { model.rows = model.rows + Answer("a", "new") }
        assertShows("a", "new", TextRange(3))
        assertEquals(listOf("a" to "A1"), model.proposals)
        assertEquals("new", model.text("a"))
    }

    /** A composition alone gives a newer row while the list has none of its key: the field shows the newer text. */
    @Test
    fun aNewerRowComposedWhileTheListHasNoneOfItsKeyIsShown() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        var shown by mutableStateOf(model.rows[0])
        ui.setContent { AnswerField(model, shown) }
        focus("a")
        ui.runOnIdle { model.rows = model.rows.drop(1) }
        assertShows("a", "A", TextRange(1))
        ui.runOnIdle { shown = Answer("a", "newer") }
        assertShows("a", "newer", TextRange(5))
        type("1")
        assertShows("a", "newer", TextRange(5))
        assertEquals(emptyList<Pair<String, String>>(), model.proposals)
    }

    @Test
    fun aFocusedRowDeletedFromALazyColumnSendsNothingMore() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        type("1")
        ui.runOnIdle { model.rows = model.rows.drop(1) }
        ui.onNodeWithTag("a").assertDoesNotExist()
        type("2")
        assertEquals(listOf("a" to "A1"), model.proposals)
        assertEquals(listOf(Answer("b", "B")), model.rows)
    }

    @Test
    fun aRowRemovedAndAddedBackInOneTurnShowsTheModelsText() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        type("1")
        ui.runOnIdle {
            model.rows = model.rows.drop(1)
            model.rows = listOf(Answer("a", "fresh")) + model.rows
        }
        assertShows("a", "fresh", TextRange(5))
        assertEquals("fresh", model.text("a"))
        assertEquals(listOf("a" to "A1"), model.proposals)
    }

    @Test
    fun aRowRemovedAndAddedBackWithOtherTextThenAKeyInOneTurnMakesTheKeyToTheNewText() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        type("1")
        ui.runOnIdle {
            model.rows = model.rows.drop(1)
            model.rows = listOf(Answer("a", "fresh")) + model.rows
            input.commitText("3", 1)
        }
        assertShows("a", "fresh3", TextRange(6))
        assertEquals("fresh3", model.text("a"))
        assertEquals(listOf("a" to "A1", "a" to "fresh3"), model.proposals)
    }

    /** The returned row only adds text where the key goes, so the key has no place and the new row keeps its text. */
    @Test
    fun aRowAddedBackWithTextAddedWhereAKeyInTheSameTurnGoesKeepsItsText() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        type("1")
        ui.runOnIdle {
            model.rows = model.rows.drop(1)
            model.rows = listOf(Answer("a", "A1 fresh")) + model.rows
            input.commitText("3", 1)
        }
        assertShows("a", "A1 fresh", TextRange(8))
        assertEquals("A1 fresh", model.text("a"))
        assertEquals(listOf("a" to "A1"), model.proposals)
    }

    /** A keyboard's backspace counts UTF-16 units; the half of the emoji it leaves unpaired is removed too. */
    @Test
    fun aBackspaceAfterAnEmojiInARowTakesItsWholeSurrogatePair() {
        val model = Answers(Answer("a", "a👍"))
        showLazy(model)
        focus("a")
        select(3)
        ui.runOnIdle { input.deleteSurroundingText(1, 0) }
        assertShows("a", "a", TextRange(1))
        assertEquals(listOf("a" to "a"), model.proposals)
    }

    @Test
    fun aRowRemovedAndAddedBackInSeparateTurnsStartsFromTheModelsText() {
        val model = Answers(Answer("a", "A"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        type("1")
        val old = field("a")
        ui.runOnIdle { model.rows = model.rows.drop(1) }
        ui.onNodeWithTag("a").assertDoesNotExist()
        ui.runOnIdle { model.rows = listOf(Answer("a", "fresh")) + model.rows }
        ui.runOnIdle { assertNotSame(old, fields["a"]) }
        assertShows("a", "fresh", TextRange(5))
        assertEquals(listOf("a" to "A1"), model.proposals)
    }

    @Test
    fun theModelReplacingTheFocusedRowsTextIsShownAtOnce() {
        val model = Answers(Answer("a", "abc"))
        showLazy(model)
        focus("a")
        select(1)
        ui.runOnIdle { model.change("a", "Xabc") }
        assertShows("a", "Xabc", TextRange(2))
        type("y")
        assertShows("a", "Xaybc", TextRange(3))
        assertEquals(listOf("a" to "Xaybc"), model.proposals)
    }

    @Test
    fun twoRowsWithInterleavedEditsEachGetTheirOwn() {
        val model = Answers(Answer("a", ""), Answer("b", ""), rule = upper)
        showLazy(model)
        focus("a")
        type("x")
        focus("b")
        type("y")
        focus("a")
        type("z")
        focus("b")
        type("w")
        assertShows("a", "XZ", TextRange(2))
        assertShows("b", "YW", TextRange(2))
        assertEquals(listOf("a" to "x", "b" to "y", "a" to "Xz", "b" to "Yw"), model.proposals)
    }

    @Test
    fun anUnrelatedRowsChangeLeavesTheCompositionAndTheCaret() {
        val model = Answers(Answer("a", "ab"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        select(1)
        ui.runOnIdle { input.setComposingText("n", 1) }
        val kept = field("a")
        ui.runOnIdle { assertEquals(TextRange(1, 2), kept.state.composition) }
        ui.runOnIdle { model.change("b", "changed") }
        assertShows("b", "changed", TextRange(7))
        ui.runOnIdle {
            assertSame(kept, fields["a"])
            assertEquals("anb", kept.state.text.toString())
            assertEquals(TextRange(1, 2), kept.state.composition)
            assertEquals(TextRange(2), kept.state.selection)
        }
        assertEquals(listOf("a" to "anb"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoInARowFieldProposesTheEarlierText() {
        val model = Answers(Answer("a", "x"), Answer("b", "B"))
        showLazy(model)
        focus("a")
        type("a")
        select(0)
        type("b")
        ui.runOnIdle { fields.getValue("a").state.undoState.undo() }
        assertShows("a", "xa", TextRange(0))
        assertEquals("xa", model.text("a"))
        assertEquals(listOf("a" to "xa", "a" to "bxa", "a" to "xa"), model.proposals)
    }

    @Test
    fun aRowOfAUnionTakesItsTextFromItsCase() {
        var rows: List<Item> by mutableStateOf(listOf(Item.Header("h", "Title"), Item.Card("c", "Card")))
        val proposals = mutableListOf<Pair<String, String>>()
        fun setText(key: String, text: String) {
            proposals += key to text
            rows = rows.map {
                when {
                    it.key != key -> it
                    it is Item.Header -> Item.Header(key, text.uppercase())
                    else -> Item.Card(key, text)
                }
            }
        }
        val texts = { item: Item ->
            when (item) {
                is Item.Header -> item.title
                is Item.Card -> item.text
            }
        }
        ui.setContent {
            LazyColumn {
                items(rows, key = { it.key }) { item ->
                    val text = rememberOahuTextFieldState(item, { rows }, { it.key }, texts) { setText(item.key, it) }
                    SideEffect { fields[item.key] = text }
                    BasicTextField(text.state, Modifier.testTag(item.key), inputTransformation = text.inputTransformation)
                }
            }
        }
        focus("h")
        type("s")
        assertShows("h", "TITLES", TextRange(6))
        focus("c")
        type("s")
        assertShows("c", "Cards", TextRange(5))
        assertEquals(listOf("h" to "Titles", "c" to "Cards"), proposals)
    }
}
