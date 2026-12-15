package com.adamessenmacher.oahu.compose

import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import androidx.activity.ComponentActivity
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.input.clearText
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.text.TextRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** Stands in for a generated model's editable: the setter proposes and settles before it returns, as on Android. */
private class Model(initial: String, var rule: (current: String, proposed: String) -> String = { _, p -> p }) {
    private var settled by mutableStateOf(initial)
    val proposals = mutableListOf<String>()

    var text: String
        get() = settled
        set(value) {
            proposals += value
            // A refusal writes nothing, as the runtime writes the state only when the value changes.
            val next = rule(settled, value)
            if (next != settled) settled = next
        }

    /** A change the model makes on its own. */
    fun change(text: String) {
        settled = text
    }
}

private val upper = { _: String, p: String -> p.uppercase() }
private val trim = { _: String, p: String -> p.trim() }
private val noDigits = { c: String, p: String -> if (p.any(Char::isDigit)) c else p }
private val atMostFive = { _: String, p: String -> p.take(5) }
private val notEmpty = { c: String, p: String -> p.ifEmpty { c } }
private val refuseAll = { c: String, _: String -> c }

/**
 * A bound field driven as an input method drives it, through the [InputConnection] the field's view creates. Each
 * call runs on its own idle turn of the UI thread, as a keyboard's calls arrive.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class OahuTextFieldStateTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    private lateinit var field: OahuTextFieldState
    private lateinit var input: InputConnection

    private fun show(model: Model) {
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
    }

    private fun focus() {
        ui.onNodeWithTag("field").performClick()
        input = ui.runOnIdle { checkNotNull(composeView(ui.activity.window.decorView).onCreateInputConnection(EditorInfo())) }
    }

    private fun composeView(view: View): View {
        if (view.javaClass.name.endsWith("AndroidComposeView")) return view
        if (view is ViewGroup) for (index in 0 until view.childCount) {
            runCatching { return composeView(view.getChildAt(index)) }
        }
        error("No Compose view")
    }

    private fun type(vararg texts: String) = texts.forEach { text -> ui.runOnIdle { input.commitText(text, 1) } }

    private fun backspace() = ui.runOnIdle { input.deleteSurroundingText(1, 0) }

    private fun select(start: Int, end: Int = start) = ui.runOnIdle { input.setSelection(start, end) }

    private fun assertShows(text: String, selection: TextRange) = ui.runOnIdle {
        assertEquals(text, field.state.text.toString())
        assertEquals(selection, field.state.selection)
    }

    @Test
    fun anEditTheModelAcceptsIsShownAsTyped() {
        val model = Model("")
        show(model)
        type("a", "b")
        select(1)
        type("x")
        assertShows("axb", TextRange(2))
        assertEquals(listOf("a", "ab", "axb"), model.proposals)
        assertEquals("axb", model.text)
    }

    @Test
    fun anUpperCasedEditIsShownUpperCasedWithTheCaretAfterTheKey() {
        val model = Model("", upper)
        show(model)
        type("a", "b")
        assertShows("AB", TextRange(2))
        select(1)
        type("x")
        assertShows("AXB", TextRange(2))
        assertEquals(listOf("a", "Ab", "AxB"), model.proposals)
    }

    @Test
    fun aTrimmedEditKeepsTheCaretAtTheEndOfTheText() {
        val model = Model("", trim)
        show(model)
        type("a", " ")
        assertShows("a", TextRange(1))
        type("b")
        assertShows("ab", TextRange(2))
        assertEquals(listOf("a", "a ", "ab"), model.proposals)
    }

    @Test
    fun aRefusedKeyIsRemovedAndTheCaretStaysWhereItWas() {
        val model = Model("abc", noDigits)
        show(model)
        select(2)
        type("1")
        assertShows("abc", TextRange(2))
        assertEquals(listOf("ab1c"), model.proposals)
        assertEquals("abc", model.text)
    }

    @Test
    fun theSameRefusedKeyTypedTwiceIsProposedAndRemovedEachTime() {
        val model = Model("ab", noDigits)
        show(model)
        select(2)
        type("1", "1", "c")
        assertShows("abc", TextRange(3))
        assertEquals(listOf("ab1", "ab1", "abc"), model.proposals)
    }

    @Test
    fun aLengthLimitCutsTheEndAndKeepsTheCaretAfterTheKey() {
        val model = Model("", atMostFive)
        show(model)
        type("abcdef")
        assertShows("abcde", TextRange(5))
        select(2)
        type("x")
        assertShows("abxcd", TextRange(3))
        assertEquals(listOf("abcdef", "abxcde"), model.proposals)
    }

    @Test
    fun aBackspaceAfterARefusedKeyDeletesTheCharacterBeforeTheCaret() {
        val model = Model("ab", noDigits)
        show(model)
        select(2)
        type("1")
        backspace()
        assertShows("a", TextRange(1))
        assertEquals(listOf("ab1", "a"), model.proposals)
    }

    @Test
    fun aBackspaceAfterAnUpperCasedKeyDeletesIt() {
        val model = Model("", upper)
        show(model)
        type("a", "b")
        backspace()
        assertShows("A", TextRange(1))
        assertEquals(listOf("a", "Ab", "A"), model.proposals)
    }

    @Test
    fun typingOverASelectionReplacesIt() {
        val model = Model("ABCD", upper)
        show(model)
        select(1, 3)
        type("x")
        assertShows("AXD", TextRange(2))
        assertEquals(listOf("AxD"), model.proposals)
    }

    @Test
    fun aChangeOfTheSelectionAloneProposesNothing() {
        val model = Model("abc")
        show(model)
        select(1)
        select(0, 3)
        ui.runOnIdle { input.setComposingRegion(0, 2) }
        ui.runOnIdle { input.finishComposingText() }
        assertShows("abc", TextRange(0, 3))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aCompositionTheModelAcceptsIsLeftComposing() {
        val model = Model("")
        show(model)
        ui.runOnIdle { input.setComposingText("n", 1) }
        ui.runOnIdle { input.setComposingText("ni", 1) }
        ui.runOnIdle {
            assertEquals(TextRange(0, 2), field.state.composition)
            assertEquals("ni", model.text)
        }
        ui.runOnIdle { input.commitText("你", 1) }
        assertShows("你", TextRange(1))
        assertEquals(listOf("n", "ni", "你"), model.proposals)
    }

    @Test
    fun aCompositionTheModelChangesEndsTheComposition() {
        val model = Model("", upper)
        show(model)
        ui.runOnIdle { input.setComposingText("n", 1) }
        ui.runOnIdle {
            assertEquals("N", field.state.text.toString())
            assertNull(field.state.composition)
            assertEquals(listOf("n"), model.proposals)
        }
    }

    @Test
    fun aChangeTheModelMakesWhileTheFieldIsFocusedIsShownAtOnce() {
        val model = Model("ab")
        show(model)
        select(1)
        ui.runOnIdle { model.change("zab") }
        assertShows("zab", TextRange(2))
        type("!")
        assertShows("za!b", TextRange(3))
        ui.runOnIdle { model.change("za!bc") }
        assertShows("za!bc", TextRange(3))
        assertEquals(listOf("za!b"), model.proposals)
    }

    @Test
    fun aChangeTheModelMakesDuringACompositionIsShownAtOnce() {
        val model = Model("")
        show(model)
        ui.runOnIdle { input.setComposingText("ni", 1) }
        ui.runOnIdle { model.change("server") }
        ui.runOnIdle {
            assertEquals("server", field.state.text.toString())
            assertEquals(listOf("ni"), model.proposals)
        }
    }

    @Test
    fun aChangeTheModelMakesWhileTheFieldIsNotFocusedIsShown() {
        val model = Model("ab")
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        ui.runOnIdle { model.change("cd") }
        assertShows("cd", TextRange(2))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aFieldGivenAnotherModelShowsItsValueAndProposesToIt() {
        val first = Model("first")
        val second = Model("second", upper)
        var model by mutableStateOf(first)
        ui.setContent {
            // Lambdas that capture the model of this composition, so another model means other lambdas.
            val current = model
            field = rememberOahuTextFieldState({ current.text }, { current.text = it })
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle { model = second }
        assertShows("second", TextRange(6))
        type("!")
        assertShows("SECOND!", TextRange(7))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(listOf("second!"), second.proposals)
    }

    @Test
    fun aFieldGivenAnotherPropertyShowsItsValue() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle { model = second }
        assertShows("second", TextRange(6))
        type("!")
        assertEquals("second!", second.text)
        assertEquals("first", first.text)
    }

    /**
     * A proposal that throws is not caught: the exception leaves the input method's call, as one thrown by any input
     * transformation does, and in an app it ends the process as any exception on the UI thread does. Compose then
     * leaves the field's state as it leaves it after any transformation throws, with the edit pending, so this model
     * throws only once: the edit is proposed again when the field loses focus at the end of the test.
     */
    @Test
    fun aProposalThatThrowsReachesTheInputMethodsCallAndShowsNothingNew() {
        val model = Model("ab")
        var throws = true
        ui.setContent {
            field = rememberOahuTextFieldState({ model.text }) {
                if (throws) {
                    throws = false
                    error("Refused by throwing")
                }
                model.text = it
            }
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        val failure = runCatching { ui.runOnIdle { input.commitText("c", 1) } }.exceptionOrNull()
        assertEquals("Refused by throwing", failure?.message)
        assertShows("ab", TextRange(2))
        assertEquals("ab", model.text)
    }

    @Test
    fun aFieldThatLeavesWhileComposingProposesNothingMore() {
        val model = Model("")
        var shown by mutableStateOf(true)
        ui.setContent {
            if (shown) {
                field = rememberOahuTextFieldState(model::text)
                BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
            }
        }
        focus()
        ui.runOnIdle { input.setComposingText("ni", 1) }
        ui.runOnIdle { shown = false }
        ui.runOnIdle { input.commitText("你", 1) }
        ui.runOnIdle { model.change("later") }
        ui.runOnIdle {
            assertEquals(listOf("ni"), model.proposals)
            assertEquals("ni", field.state.text.toString())
        }
    }

    @Test
    fun aClearTheModelAcceptsIsProposedOnce() {
        val model = Model("abc")
        show(model)
        ui.runOnIdle { field.state.clearText() }
        assertShows("", TextRange(0))
        assertEquals("", model.text)
        assertEquals(listOf(""), model.proposals)
    }

    @Test
    fun aClearTheModelRefusesReturnsTheFieldToTheModelsValue() {
        val model = Model("abc", notEmpty)
        show(model)
        ui.runOnIdle { field.state.clearText() }
        // The caret rule maps the end of "" to the start of "abc".
        assertShows("abc", TextRange(0))
        assertEquals("abc", model.text)
        assertEquals(listOf(""), model.proposals)
    }

    @Test
    fun aClearWhileComposingIsProposedAndTheNextKeyStartsClean() {
        val model = Model("")
        show(model)
        ui.runOnIdle { input.setComposingText("wor", 1) }
        ui.runOnIdle { field.state.clearText() }
        ui.runOnIdle { assertEquals("", model.text) }
        type("x")
        assertShows("x", TextRange(1))
        assertEquals(listOf("wor", "", "x"), model.proposals)
    }

    @Test
    fun anEditTheAppMakesIsProposedAndShowsWhatTheModelSettledOn() {
        val model = Model("AB", upper)
        show(model)
        select(1)
        ui.runOnIdle { field.state.edit { replace(1, 1, "x") } }
        assertShows("AXB", TextRange(2))
        assertEquals("AXB", model.text)
        assertEquals(listOf("AxB"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterTypingProposesTheEarlierTextOnce() {
        val model = Model("x")
        show(model)
        type("a")
        select(0)
        type("b")
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("xa", TextRange(0))
        assertEquals("xa", model.text)
        assertEquals(listOf("xa", "bxa", "xa"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterTheModelsOwnChangeProposesTheTextBeforeIt() {
        val model = Model("", upper)
        show(model)
        type("a", "b")
        ui.runOnIdle { model.change("XAB") }
        assertShows("XAB", TextRange(3))
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("AB", TextRange(2))
        assertEquals("AB", model.text)
        assertEquals(listOf("a", "Ab", "AB"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoToATextTheModelNowRefusesReturnsTheFieldToTheModelsValue() {
        val model = Model("")
        show(model)
        type("a", "b")
        ui.runOnIdle { model.rule = refuseAll }
        ui.runOnIdle { field.state.undoState.undo() }
        // Compose undoes both keys as one; the caret rule maps the end of "" to the start of "ab".
        assertShows("ab", TextRange(0))
        assertEquals("ab", model.text)
        assertEquals(listOf("a", "ab", ""), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun redoIsProposedToo() {
        val model = Model("")
        show(model)
        type("a", "b")
        ui.runOnIdle { field.state.undoState.undo() }
        ui.runOnIdle { field.state.undoState.redo() }
        assertShows("ab", TextRange(2))
        assertEquals("ab", model.text)
        assertEquals(listOf("a", "ab", "", "ab"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aFieldGivenAnotherModelAfterUndoShowsItsValueAndProposesNothingToIt() {
        val first = Model("")
        val second = Model("second")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        type("a", "b")
        ui.runOnIdle { field.state.undoState.undo() }
        ui.runOnIdle { model = second }
        assertShows("second", TextRange(0))
        assertEquals(listOf("a", "ab", ""), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    /**
     * A clear and a switch in the same turn: the clear is read before the composition that takes the new property, so
     * it goes to the model the field was bound to, and the new model's value is shown with nothing proposed to it.
     */
    @Test
    fun aFieldGivenAnotherModelAsItIsClearedProposesNothingToTheNewOne() {
        val first = Model("same")
        val second = Model("same")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle {
            model = second
            field.state.clearText()
        }
        assertShows("same", TextRange(0))
        assertEquals(listOf(""), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    /**
     * A text written in the composition that gives the field another property, before the field takes it: the effect
     * has not seen the text yet when the new property arrives, and must not propose it to the new model, although the
     * new model's value is the text the field and the old model agreed on.
     */
    @Test
    fun aTextWrittenAsTheFieldTakesAnotherModelIsNotProposedToIt() {
        val first = Model("same")
        val second = Model("same")
        var model by mutableStateOf(first)
        var clear = false
        ui.setContent {
            val current = model
            SideEffect {
                if (clear) {
                    clear = false
                    field.state.clearText()
                }
            }
            field = rememberOahuTextFieldState(current::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle {
            clear = true
            model = second
        }
        assertShows("same", TextRange(0))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    @Test
    fun aFieldGivenAnotherModelWithTheSameValueProposesALaterClearToIt() {
        val first = Model("same")
        val second = Model("same")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle { model = second }
        ui.runOnIdle { field.state.clearText() }
        assertShows("", TextRange(0))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(listOf(""), second.proposals)
    }
    // Two events in one turn, before the effect runs between them: a key (K), a change the model makes (M), a write
    // past the input transformation by the app (W) or by undo (U), and a switch to another model (S).

    @Test
    fun aKeyThenAModelChangeInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        show(model)
        select(2)
        ui.runOnIdle {
            input.commitText("c", 1)
            model.change("ab")
        }
        assertShows("ab", TextRange(2))
        assertEquals("ab", model.text)
        assertEquals(listOf("abc"), model.proposals)
    }

    @Test
    fun aKeyThenAClearInOneTurnProposesTheClear() {
        val model = Model("ab")
        show(model)
        select(2)
        ui.runOnIdle {
            input.commitText("c", 1)
            field.state.clearText()
        }
        assertShows("", TextRange(0))
        assertEquals("", model.text)
        assertEquals(listOf("abc", ""), model.proposals)
    }

    @Test
    fun aKeyThenAnotherKeyInOneTurnProposesEachOnce() {
        val model = Model("", upper)
        show(model)
        ui.runOnIdle {
            input.commitText("a", 1)
            input.commitText("b", 1)
        }
        assertShows("AB", TextRange(2))
        assertEquals(listOf("a", "Ab"), model.proposals)
    }

    @Test
    fun aClearThenAKeyInOneTurnProposesTheKeyOnTheClearedText() {
        val model = Model("ab")
        show(model)
        ui.runOnIdle {
            field.state.clearText()
            input.commitText("x", 1)
        }
        assertShows("x", TextRange(1))
        assertEquals("x", model.text)
        assertEquals(listOf("x"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyInOneTurnProposesTheKeyOnTheTextShown() {
        val model = Model("ab")
        show(model)
        select(2)
        ui.runOnIdle {
            model.change("zz")
            input.commitText("c", 1)
        }
        assertShows("abc", TextRange(3))
        assertEquals("abc", model.text)
        assertEquals(listOf("abc"), model.proposals)
    }

    @Test
    fun aClearThenAModelChangeInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        show(model)
        ui.runOnIdle {
            field.state.clearText()
            model.change("zz")
        }
        assertShows("zz", TextRange(0))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aModelChangeThenAClearInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        show(model)
        ui.runOnIdle {
            model.change("zz")
            field.state.clearText()
        }
        assertShows("zz", TextRange(0))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun anAppWriteThenAnotherInOneTurnProposesTheLastOnce() {
        val model = Model("ab")
        show(model)
        ui.runOnIdle {
            field.state.clearText()
            field.state.edit { append("x") }
        }
        assertShows("x", TextRange(1))
        assertEquals(listOf("x"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun anUndoThenAKeyInOneTurnProposesTheKeyOnTheUndoneText() {
        val model = Model("")
        show(model)
        type("a", "b")
        ui.runOnIdle {
            field.state.undoState.undo()
            input.commitText("x", 1)
        }
        assertShows("x", TextRange(1))
        assertEquals("x", model.text)
        assertEquals(listOf("a", "ab", "x"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aKeyThenAnUndoInOneTurnProposesTheUndoneText() {
        val model = Model("")
        show(model)
        type("a")
        ui.runOnIdle {
            input.commitText("b", 1)
            field.state.undoState.undo()
        }
        assertShows("", TextRange(0))
        assertEquals("", model.text)
        assertEquals(listOf("a", "ab", ""), model.proposals)
    }

    /** The key arrives before the composition that gives the field the new property, so the old model takes it. */
    @Test
    fun aSwitchThenAKeyInOneTurnGivesTheKeyToTheOldModelAndShowsTheNewOne() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle {
            model = second
            input.commitText("!", 1)
        }
        assertShows("second", TextRange(6))
        assertEquals(listOf("first!"), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    @Test
    fun aSwitchThenTheNewModelsChangeInOneTurnShowsTheChange() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        ui.runOnIdle {
            model = second
            second.change("changed")
        }
        assertShows("changed", TextRange(7))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterASwitchBringsBackNothingOfTheOldModel() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        type("!")
        ui.runOnIdle { model = second }
        assertShows("second", TextRange(6))
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            field.state.undoState.undo()
        }
        assertShows("second", TextRange(6))
        assertEquals(emptyList<String>(), second.proposals)
        type("?")
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("second", TextRange(6))
        assertEquals(listOf("second?", "second"), second.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterASwitchToAModelWithTheSameTextBringsBackNothingOfTheOldModel() {
        val first = Model("a")
        val second = Model("ab")
        var model by mutableStateOf(first)
        ui.setContent {
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        type("b")
        assertShows("ab", TextRange(2))
        ui.runOnIdle { model = second }
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            field.state.undoState.undo()
        }
        assertShows("ab", TextRange(2))
        assertEquals("ab", second.text)
        assertEquals(emptyList<String>(), second.proposals)
    }

    /** The two-function form tells a model only by its value, so a model with the same text keeps the history. */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun functionsOfAModelWithTheSameTextKeepTheHistory() {
        val first = Model("a")
        val second = Model("ab")
        var model by mutableStateOf(first)
        ui.setContent {
            val current = model
            field = rememberOahuTextFieldState({ current.text }, { current.text = it })
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        type("b")
        ui.runOnIdle { model = second }
        ui.runOnIdle { assertEquals(true, field.state.undoState.canUndo) }
    }
}
