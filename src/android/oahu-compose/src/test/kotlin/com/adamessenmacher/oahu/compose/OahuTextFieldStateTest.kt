package com.adamessenmacher.oahu.compose

import android.view.View
import android.view.ViewGroup
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import androidx.activity.ComponentActivity
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.input.clearText
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.text.TextRange
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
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
private val atMostFour = { _: String, p: String -> p.take(4) }
private val slashAfterTwoDigits = { _: String, p: String -> if (p.length == 2 && p.all(Char::isDigit)) "$p/" else p }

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

    private fun forwardDelete() = ui.runOnIdle { input.deleteSurroundingText(0, 1) }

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
    fun aRefusedDigitIsRemovedAndTheCaretStaysWhereItWas() {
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

    // An edit the model settles back on the text from before it, as a refusal does: the field shows that text with the
    // caret at the end of the selection from before the edit, collapsed, rather than a caret mapped from the typed
    // text.

    @Test
    fun aRefusedBackspaceAtTheEndLeavesTheCaretAtTheEnd() {
        val model = Model("abc", refuseAll)
        show(model)
        select(3)
        backspace()
        assertShows("abc", TextRange(3))
        assertEquals(listOf("ab"), model.proposals)
    }

    @Test
    fun aRefusedBackspaceInTheMiddleLeavesTheCaretWhereItWas() {
        val model = Model("abc", refuseAll)
        show(model)
        select(2)
        backspace()
        assertShows("abc", TextRange(2))
        assertEquals(listOf("ac"), model.proposals)
    }

    @Test
    fun threeRefusedBackspacesInARowLeaveTheCaretWhereItWas() {
        val model = Model("abc", refuseAll)
        show(model)
        select(3)
        backspace()
        backspace()
        backspace()
        assertShows("abc", TextRange(3))
        assertEquals(listOf("ab", "ab", "ab"), model.proposals)
    }

    @Test
    fun aRefusedForwardDeleteInTheMiddleLeavesTheCaretWhereItWas() {
        val model = Model("abc", refuseAll)
        show(model)
        select(1)
        forwardDelete()
        assertShows("abc", TextRange(1))
        assertEquals(listOf("ac"), model.proposals)
    }

    @Test
    fun aRefusedForwardDeleteAtTheStartLeavesTheCaretAtTheStart() {
        val model = Model("abc", refuseAll)
        show(model)
        select(0)
        forwardDelete()
        assertShows("abc", TextRange(0))
        assertEquals(listOf("bc"), model.proposals)
    }

    @Test
    fun aRefusedDigitTypedOverASelectionPutsTheCaretAfterIt() {
        val model = Model("abc", noDigits)
        show(model)
        select(1, 3)
        type("1")
        assertShows("abc", TextRange(3))
        assertEquals(listOf("a1"), model.proposals)
    }

    @Test
    fun aRefusedDigitTypedOverAReversedSelectionPutsTheCaretAfterIt() {
        val model = Model("abc", noDigits)
        show(model)
        // Only the selection changes, so nothing is proposed.
        ui.runOnIdle { field.state.edit { selection = TextRange(3, 1) } }
        assertShows("abc", TextRange(3, 1))
        type("1")
        assertShows("abc", TextRange(3))
        assertEquals(listOf("a1"), model.proposals)
    }

    /** The caret rule would map the start of "ab", where the deletion leaves the caret, to 0. */
    @Test
    fun aRefusedDeletionOfARepeatedRunPutsTheCaretAfterIt() {
        val model = Model("abab", refuseAll)
        show(model)
        select(0, 2)
        // A keyboard deletes a selection by committing an empty text over it.
        type("")
        assertShows("abab", TextRange(2))
        assertEquals(listOf("ab"), model.proposals)
    }

    /** A key the model normalizes back to the text it replaced is not told from a refusal, and is not overwritten. */
    @Test
    fun aKeyTheModelNormalizesBackToTheSelectedTextPutsTheCaretAfterIt() {
        val model = Model("A", upper)
        show(model)
        select(0, 1)
        type("a")
        assertShows("A", TextRange(1))
        type("b")
        assertShows("AB", TextRange(2))
        assertEquals(listOf("a", "Ab"), model.proposals)
    }

    @Test
    fun aRefusedEditNextToAnEmojiOfSeveralCodePointsKeepsTheCaretAfterIt() {
        val model = Model("a👍🏽b", refuseAll)
        show(model)
        select(5)
        type("1")
        assertShows("a👍🏽b", TextRange(5))
        backspace()
        assertShows("a👍🏽b", TextRange(5))
        forwardDelete()
        assertShows("a👍🏽b", TextRange(5))
        assertEquals(3, model.proposals.size)
    }

    @Test
    fun aRefusedKeyDuringACompositionEndsItAndRestoresTheCaret() {
        val model = Model("ab", noDigits)
        show(model)
        select(2)
        ui.runOnIdle { input.setComposingText("n", 1) }
        ui.runOnIdle { assertEquals(TextRange(2, 3), field.state.composition) }
        ui.runOnIdle { input.setComposingText("n1", 1) }
        ui.runOnIdle {
            assertEquals("abn", field.state.text.toString())
            assertNull(field.state.composition)
            assertEquals(TextRange(3), field.state.selection)
            assertEquals(listOf("abn", "abn1"), model.proposals)
        }
    }

    // An edit the model settles back on the text from before it, where the typed text up to the caret starts that
    // text: the caret stays where the edit put it, so a key a length limit cuts moves it over the character it equals.

    /** raf:b29fe5bdc7. Each key moves the caret, so the next one lands after it. */
    @Test
    fun keysTypedOverAFieldAtItsLengthLimitEachMoveTheCaret() {
        val model = Model("0000", atMostFour)
        show(model)
        select(0)
        type("0")
        assertShows("0000", TextRange(1))
        type("9", "3", "0")
        assertShows("0930", TextRange(4))
        assertEquals(listOf("00000", "09000", "09300", "09300"), model.proposals)
    }

    @Test
    fun aKeyTypedInTheMiddleOfARunAtTheLengthLimitMovesTheCaretOverIt() {
        val model = Model("0000", atMostFour)
        show(model)
        select(2)
        type("0")
        assertShows("0000", TextRange(3))
    }

    @Test
    fun aRefusedKeyEqualToTheNextCharacterStepsOverIt() {
        val model = Model("abc", refuseAll)
        show(model)
        select(1)
        type("b")
        assertShows("abc", TextRange(2))
        assertEquals(listOf("abbc"), model.proposals)
    }

    @Test
    fun aRefusedKeyOtherThanTheNextCharacterLeavesTheCaret() {
        val model = Model("abc", refuseAll)
        show(model)
        select(1)
        type("x")
        assertShows("abc", TextRange(1))
    }

    @Test
    fun aRefusedPasteThatStartsWithTheNextCharacterLeavesTheCaret() {
        val model = Model("abc", refuseAll)
        show(model)
        select(1)
        type("bz")
        assertShows("abc", TextRange(1))
        assertEquals(listOf("abzbc"), model.proposals)
    }

    @Test
    fun aRefusedKeyEqualToAnEmojiAfterTheCaretStepsOverItAndAPasteDoesNot() {
        val model = Model("a👍🏽b", refuseAll)
        show(model)
        select(1)
        type("👍🏽")
        assertShows("a👍🏽b", TextRange(5))
        select(1)
        type("👍🏽z")
        assertShows("a👍🏽b", TextRange(1))
        assertEquals(listOf("a👍🏽👍🏽b", "a👍🏽z👍🏽b"), model.proposals)
    }

    /**
     * A known limit: a paste the limit cuts back to the text from before it goes back to where it started, not to where
     * the kept part of it ends, unless the pasted text is the text after the caret.
     */
    @Test
    fun aPasteALengthLimitCutsBackToTheOldTextLeavesTheCaretWhereThePasteStarted() {
        val model = Model("0000", atMostFour)
        show(model)
        select(3)
        type("0a")
        assertShows("0000", TextRange(3))
        select(1)
        type("00")
        assertShows("0000", TextRange(3))
    }

    /** A paste the limit cuts to another text goes through the caret rule. */
    @Test
    fun aPasteALengthLimitCutsToAnotherTextIsMappedByTheCaretRule() {
        val model = Model("0000", atMostFour)
        show(model)
        select(3)
        type("12")
        assertShows("0001", TextRange(4))
    }

    /** raf:d4fee50903. The typed text up to the caret starts the restored text, but the caret splits a grapheme. */
    @Test
    fun aRefusedKeyThatWouldEndInsideAGraphemeLeavesTheCaret() {
        val model = Model("👍🏽b", refuseAll)
        show(model)
        select(0)
        type("👍")
        assertShows("👍🏽b", TextRange(0))
        ui.runOnIdle { model.rule = { _, p -> p } }
        type("x")
        assertShows("x👍🏽b", TextRange(1))
    }

    @Test
    fun aRefusedLetterBeforeTheSameLetterWithACombiningMarkLeavesTheCaret() {
        val model = Model("e\u0301x", refuseAll)
        show(model)
        select(0)
        type("e")
        assertShows("e\u0301x", TextRange(0))
    }

    /** A refused key over a selection that the restored text starts with, up to the caret, keeps the caret there. */
    @Test
    fun aRefusedKeyOverASelectionThatTheTextStartsWithKeepsTheCaretAfterIt() {
        val model = Model("abc", refuseAll)
        show(model)
        select(0, 2)
        type("a")
        assertShows("abc", TextRange(1))
    }

    /**
     * Every text of up to 3 parts over "a", "👍", a skin tone and a combining acute, which join into graphemes, every
     * caret between two graphemes and every single part typed there, under a model that refuses every edit and one
     * that keeps the first 2 graphemes: where the model settled on another text than the typed one, the field's caret
     * is between two graphemes of the text it shows. An edit settled as typed keeps the caret the field gave it, which
     * can be inside a grapheme: "a" typed before a lone combining acute joins it, and the caret is between them.
     */
    @Test
    fun eachKeyOverPartsThatJoinLeavesTheCaretBetweenGraphemes() {
        val parts = listOf("a", "👍", "\uD83C\uDFFD", "\u0301")
        val texts = mutableListOf("")
        var level = listOf("")
        repeat(3) {
            level = level.flatMap { text -> parts.map { text + it } }
            texts += level
        }
        val rules = listOf(refuseAll, { _: String, p: String -> graphemes(p).take(2).joinToString("") })
        val model = Model("")
        show(model)
        val wrong = mutableListOf<String>()
        for (rule in rules) for (text in texts) {
            val boundaries = graphemes(text).runningFold(0) { at, unit -> at + unit.length }
            for (caret in boundaries) for (key in parts) {
                ui.runOnIdle {
                    model.rule = { _, p -> p }
                    model.change(text)
                }
                select(caret)
                ui.runOnIdle { model.rule = rule }
                type(key)
                val (shown, selection) = ui.runOnIdle { field.state.text.toString() to field.state.selection }
                if (shown == text.substring(0, caret) + key + text.substring(caret)) continue
                val shownBoundaries = graphemes(shown).runningFold(0) { at, unit -> at + unit.length }
                if (!selection.collapsed || selection.start !in shownBoundaries) {
                    wrong += "${codes(text)} at $caret, ${codes(key)}: ${codes(shown)} $selection"
                }
            }
        }
        assertEquals(emptyList<String>(), wrong)
    }

    private fun codes(text: String) = text.codePoints().toArray().joinToString(" ", "[", "]") { "%X".format(it) }

    /** A known limit: a model that changes a key and cuts the text in one step settles on a third text, mapped. */
    @Test
    fun aKeyTheModelChangesAndCutsInOneStepCanMisplaceTheCaret() {
        val model = Model("00A") { _, p -> p.uppercase().take(3) }
        show(model)
        select(0)
        type("a")
        assertShows("A00", TextRange(3))
    }

    /**
     * Every text of up to 4 characters over "01", every caret and every single key, under a model that keeps the first
     * 4 characters: the caret is where the kept part of the typed text up to it ends.
     */
    @Test
    fun eachKeyUnderALengthLimitPutsTheCaretAfterWhatItKept() {
        val model = Model("", atMostFour)
        show(model)
        val texts = (0..4).flatMap { length ->
            (0 until (1 shl length)).map { bits ->
                (0 until length).joinToString("") { if (bits shr it and 1 == 1) "1" else "0" }
            }
        }
        val wrong = mutableListOf<String>()
        for (text in texts) for (caret in 0..text.length) for (key in listOf("0", "1")) {
            ui.runOnIdle { model.change(text) }
            select(caret)
            type(key)
            val typed = text.substring(0, caret) + key + text.substring(caret)
            val expected = TextRange(minOf(caret + 1, 4))
            val shown = ui.runOnIdle { field.state.text.toString() to field.state.selection }
            if (shown != (typed.take(4) to expected)) wrong += "\"$text\" at $caret, $key: $shown"
        }
        assertEquals(emptyList<String>(), wrong)
    }

    // Text the model adds exactly at the caret comes before it: the caret's offset is in the common suffix, and that
    // wins over the prefix.

    @Test
    fun digitsTheModelAddsAtTheCaretComeBeforeIt() {
        val model = Model("") { _, p -> if (p.isNotEmpty() && '.' !in p) "$p.00" else p }
        show(model)
        type("5")
        assertShows("5.00", TextRange(4))
        assertEquals(listOf("5"), model.proposals)
    }

    @Test
    fun aSeparatorTheModelAddsAtTheCaretComesBeforeIt() {
        val model = Model("1", slashAfterTwoDigits)
        show(model)
        select(1)
        type("2")
        assertShows("12/", TextRange(3))
        assertEquals(listOf("12"), model.proposals)
    }

    // The known limit: a backspace after text the model adds back at once settles back on the text from before it, as
    // a refused backspace does, so it changes nothing. Such a model handles that deletion itself, or adds the text only
    // with the next key.

    @Test
    fun aBackspaceAfterASeparatorTheModelAddsBackDoesNothing() {
        val model = Model("1", slashAfterTwoDigits)
        show(model)
        select(1)
        type("2")
        backspace()
        backspace()
        assertShows("12/", TextRange(3))
        assertEquals(listOf("12", "12", "12"), model.proposals)
    }

    @Test
    fun aModelThatHandlesTheDeletionOfItsSeparatorLetsABackspaceThroughIt() {
        val model = Model("1") { c, p -> if (c == "$p/") p.dropLast(1) else slashAfterTwoDigits(c, p) }
        show(model)
        select(1)
        type("2")
        assertShows("12/", TextRange(3))
        backspace()
        assertShows("1", TextRange(1))
        assertEquals(listOf("12", "12"), model.proposals)
    }

    @Test
    fun aModelThatAddsItsSeparatorWithTheNextDigitLetsABackspaceThroughIt() {
        val model = Model("") { _, p -> if (p.length == 3 && p.all(Char::isDigit)) p.take(2) + "/" + p.drop(2) else p }
        show(model)
        type("1", "2")
        assertShows("12", TextRange(2))
        type("3")
        assertShows("12/3", TextRange(4))
        backspace()
        assertShows("12/", TextRange(3))
        backspace()
        assertShows("12", TextRange(2))
        assertEquals(listOf("1", "12", "123", "12/", "12"), model.proposals)
    }

    @Test
    fun aKeyTheModelChangesToAThirdTextPutsTheCaretAfterWhatReplacedIt() {
        val model = Model("abcd") { c, p -> if (p == "abXcd") "abYYcd" else c }
        show(model)
        select(2)
        type("X")
        assertShows("abYYcd", TextRange(4))
        assertEquals(listOf("abXcd"), model.proposals)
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
        // A clear is written past the input transformation, so there is no selection from before it to restore: the
        // caret rule maps the end of "", which is in the common suffix, to the end of "abc".
        assertShows("abc", TextRange(3))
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
        // Compose undoes both keys as one. An undo is written past the input transformation, so the caret rule maps
        // the end of "", which is in the common suffix, to the end of "ab".
        assertShows("ab", TextRange(2))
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
    fun undoAfterARefusedKeyUndoesTheKeyBeforeIt() {
        val model = Model("ab", noDigits)
        show(model)
        select(2)
        type("c", "1")
        assertShows("abc", TextRange(3))
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("ab", TextRange(2))
        assertEquals(listOf("abc", "abc1", "ab"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aRefusedKeyLeavesNothingToUndoAndKeepsRedo() {
        val model = Model("x", noDigits)
        show(model)
        select(1)
        type("a", "b")
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("x", TextRange(1))
        type("1")
        assertShows("x", TextRange(1))
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            assertEquals(true, field.state.undoState.canRedo)
            field.state.undoState.redo()
        }
        assertShows("xab", TextRange(3))
        assertEquals(listOf("xa", "xab", "x", "x1", "xab"), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterKeysTheModelUpperCasesUndoesThemAsOne() {
        val model = Model("", upper)
        show(model)
        type("a", "b", "c")
        assertShows("ABC", TextRange(3))
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("", TextRange(0))
        assertEquals(listOf("a", "Ab", "ABc", ""), model.proposals)
    }

    /**
     * The "1" is typed onto the model's "abX" and refused. The model's value replaces the whole "ab" the field showed,
     * a step that Compose does not merge with the keys typed before it, so Undo takes back the model's change alone.
     */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterAModelChangeThenARefusedKeyInOneTurnUndoesTheModelsChangeAlone() {
        val model = Model("", noDigits)
        show(model)
        type("a", "b")
        select(0)
        ui.runOnIdle {
            model.change("abX")
            input.commitText("1", 1)
        }
        assertShows("abX", TextRange(0))
        ui.runOnIdle { field.state.undoState.undo() }
        assertShows("ab", TextRange(0))
        assertEquals(listOf("a", "ab", "1abX", "ab"), model.proposals)
    }

    /** Undo would only write the refused clear again, so the history is cleared and nothing is proposed again. */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aClearTheModelRefusesLeavesNothingToUndo() {
        val model = Model("abc", notEmpty)
        show(model)
        select(0, 3)
        type("x")
        ui.runOnIdle { field.state.clearText() }
        assertShows("x", TextRange(1))
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            assertEquals(false, field.state.undoState.canRedo)
            field.state.undoState.undo()
        }
        assertShows("x", TextRange(1))
        assertEquals(listOf("x", ""), model.proposals)
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aClearTheModelSettlesOnAnotherTextLeavesNothingToUndo() {
        val model = Model("") { _, p -> p.ifEmpty { "0" } }
        show(model)
        type("5")
        ui.runOnIdle { field.state.clearText() }
        assertShows("0", TextRange(1))
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            field.state.undoState.undo()
        }
        assertShows("0", TextRange(1))
        assertEquals(listOf("5", ""), model.proposals)
    }

    // Two events in one turn, before the effect runs between them: a key (K), a change the model makes (M), a write
    // past the input transformation by the app (W) or by undo (U).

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
    fun aModelChangeThenAKeyInOneTurnMakesTheKeyToTheModelsValue() {
        val model = Model("ab")
        show(model)
        select(2)
        ui.runOnIdle {
            model.change("zz")
            input.commitText("c", 1)
        }
        assertShows("zzc", TextRange(3))
        assertEquals("zzc", model.text)
        assertEquals(listOf("zzc"), model.proposals)
    }

    @Test
    fun aClearThenAModelChangeInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        show(model)
        ui.runOnIdle {
            field.state.clearText()
            model.change("zz")
        }
        assertShows("zz", TextRange(2))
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
        assertShows("zz", TextRange(2))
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

    // A change the model makes, then an edit, in one turn: the effect has not shown the change, so the edit is made to
    // the model's value and that text is proposed, with the selection the edit left carried into it. When the edit has
    // no place in the model's value, or a write is pending as well, the model's value wins and nothing is proposed.

    /** Shows [model] selected from [start] to [end], then changes it to [changed] and makes [edit], in one turn. */
    private fun changeThenEdit(model: Model, start: Int, end: Int, changed: String, edit: InputConnection.() -> Unit) {
        show(model)
        select(start, end)
        ui.runOnIdle {
            model.change(changed)
            input.edit()
        }
    }

    @Test
    fun aModelChangeThenAKeyAtTheEndInOneTurnAddsTheKeyAfterTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "xab") { commitText("c", 1) }
        assertShows("xabc", TextRange(4))
        assertEquals(listOf("xabc"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyAtTheStartInOneTurnAddsTheKeyBeforeTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 0, 0, "abz") { commitText("c", 1) }
        assertShows("cabz", TextRange(1))
        assertEquals(listOf("cabz"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyInAPartItDidNotChangeInOneTurnAddsTheKeyThere() {
        val model = Model("abcd")
        changeThenEdit(model, 2, 2, "Abcd") { commitText("y", 1) }
        assertShows("Abycd", TextRange(3))
        assertEquals(listOf("Abycd"), model.proposals)
    }

    @Test
    fun aModelChangeThenABackspaceInOneTurnDeletesFromTheModelsValue() {
        val model = Model("abc")
        changeThenEdit(model, 3, 3, "Zabc") { deleteSurroundingText(1, 0) }
        assertShows("Zab", TextRange(3))
        assertEquals(listOf("Zab"), model.proposals)
    }

    @Test
    fun aModelChangeThenAForwardDeleteInOneTurnDeletesFromTheModelsValue() {
        val model = Model("abc")
        changeThenEdit(model, 0, 0, "abcZ") { deleteSurroundingText(0, 1) }
        assertShows("bcZ", TextRange(0))
        assertEquals(listOf("bcZ"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyOverASelectionInOneTurnReplacesItInTheModelsValue() {
        val model = Model("abcd")
        changeThenEdit(model, 1, 3, "abcdZ") { commitText("x", 1) }
        assertShows("axdZ", TextRange(2))
        assertEquals(listOf("axdZ"), model.proposals)
    }

    /** The buffer's text is replaced with the model's value and the key, which ends the composition. */
    @Test
    fun aModelChangeThenAComposingKeyInOneTurnEndsTheComposition() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "zz") { setComposingText("n", 1) }
        assertShows("zzn", TextRange(3))
        ui.runOnIdle { assertNull(field.state.composition) }
        assertEquals(listOf("zzn"), model.proposals)
    }

    @Test
    fun aModelChangeThenAPasteInOneTurnAddsThePasteToTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "zz") { commitText("xyz", 1) }
        assertShows("zzxyz", TextRange(5))
        assertEquals(listOf("zzxyz"), model.proposals)
    }

    @Test
    fun aModelChangeThenAnEmojiInOneTurnPutsTheCaretAfterTheWholeEmoji() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "Zab") { commitText("👍🏽", 1) }
        assertShows("Zab👍🏽", TextRange(7))
        assertEquals(listOf("Zab👍🏽"), model.proposals)
    }

    @Test
    fun aModelChangeOfAnEmojiThenAKeyBeforeItInOneTurnKeepsTheModelsEmoji() {
        val model = Model("a👍🏽b")
        changeThenEdit(model, 1, 1, "a👍b") { commitText("x", 1) }
        assertShows("ax👍b", TextRange(2))
        assertEquals(listOf("ax👍b"), model.proposals)
    }

    // Compose reports a change by the UTF-16 units that changed, so a grapheme typed over another can be a change that
    // starts or ends inside the selected grapheme: "😀" over "👍" changes the low half alone. Such a change replaces
    // that whole grapheme.

    /** raf:fa162de778. Both emoji start with U+D83D, so Compose reports only the low half as changed. */
    @Test
    fun aModelChangeThenAnEmojiOverOneThatSharesItsHighHalfInOneTurnReplacesItInTheModelsValue() {
        val model = Model("a👍b")
        changeThenEdit(model, 1, 3, "za👍b") { commitText("😀", 1) }
        assertShows("za😀b", TextRange(4))
        assertEquals(listOf("za😀b"), model.proposals)
    }

    /** Both emoji end with U+DE01, so Compose reports only the high half as changed. */
    @Test
    fun aModelChangeThenAnEmojiOverOneThatSharesItsLowHalfInOneTurnReplacesItInTheModelsValue() {
        val model = Model("a😁b")
        changeThenEdit(model, 1, 3, "za😁b") { commitText("🈁", 1) }
        assertShows("za🈁b", TextRange(4))
        assertEquals(listOf("za🈁b"), model.proposals)
    }

    /** Compose reports only the low half of the skin tone as changed. */
    @Test
    fun aModelChangeThenAnEmojiOverOneOfAnotherSkinToneInOneTurnReplacesItInTheModelsValue() {
        val model = Model("a👍🏽b")
        changeThenEdit(model, 1, 5, "za👍🏽b") { commitText("👍🏿", 1) }
        assertShows("za👍🏿b", TextRange(6))
        assertEquals(listOf("za👍🏿b"), model.proposals)
    }

    /** Compose reports three units put in before the low half of "👨" as the change, which grows the text by three. */
    @Test
    fun aModelChangeThenALongerJoinedEmojiOverAJoinedOneInOneTurnReplacesItInTheModelsValue() {
        val couple = "👩\u200D❤\uFE0F\u200D👨"
        val kiss = "👩\u200D❤\uFE0F\u200D💋\u200D👨"
        val model = Model("a${couple}b")
        changeThenEdit(model, 1, 9, "za${couple}b") { commitText(kiss, 1) }
        assertShows("za${kiss}b", TextRange(13))
        assertEquals(listOf("za${kiss}b"), model.proposals)
    }

    /** The change is widened to the emoji's start, where the model's "Z" ends, and no further. */
    @Test
    fun aModelChangeJustBeforeAnEmojiThenAnEmojiOverItInOneTurnReplacesItInTheModelsValue() {
        val model = Model("a👍b")
        changeThenEdit(model, 1, 3, "aZ👍b") { commitText("😀", 1) }
        assertShows("aZ😀b", TextRange(4))
        assertEquals(listOf("aZ😀b"), model.proposals)
    }

    /** The change is widened to the emoji's end, where the model's "Z" starts, and no further. */
    @Test
    fun aModelChangeJustAfterAnEmojiThenAnEmojiOverItInOneTurnReplacesItInTheModelsValue() {
        val model = Model("a😁b")
        changeThenEdit(model, 1, 3, "a😁Zb") { commitText("🈁", 1) }
        assertShows("a🈁Zb", TextRange(3))
        assertEquals(listOf("a🈁Zb"), model.proposals)
    }

    /** The backspace takes only the skin tone, inside "👍🏽", so the change is "👍" put in place of the whole emoji. */
    @Test
    fun aModelChangeThenABackspaceAfterAnEmojiWithASkinToneInOneTurnTakesTheToneFromTheModelsValue() {
        val model = Model("a👍🏽b")
        changeThenEdit(model, 5, 5, "za👍🏽b") { deleteSurroundingText(1, 0) }
        assertShows("za👍b", TextRange(4))
        assertEquals(listOf("za👍b"), model.proposals)
    }

    /** The end of the backspace is strictly inside the part where "Hello" and the model's value differ. */
    @Test
    fun aModelChangeThenAnEditInsideThePartItChangedInOneTurnShowsTheModelsValue() {
        val model = Model("Hello")
        changeThenEdit(model, 5, 5, "Goodbye world") { deleteSurroundingText(1, 0) }
        assertShows("Goodbye world", TextRange(13))
        assertEquals("Goodbye world", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    /** The "c" could go before or after the "c" the model added, so the key has no place. */
    @Test
    fun aModelChangeThatAddsTextThenAKeyWhereItAddedItInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "abc") { commitText("c", 1) }
        assertShows("abc", TextRange(3))
        assertEquals("abc", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyTheModelRefusesInOneTurnShowsTheModelsValue() {
        val model = Model("ab", noDigits)
        changeThenEdit(model, 2, 2, "zz") { commitText("1", 1) }
        assertShows("zz", TextRange(2))
        assertEquals("zz", model.text)
        assertEquals(listOf("zz1"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyTheModelUpperCasesInOneTurnShowsItUpperCased() {
        val model = Model("ab", upper)
        changeThenEdit(model, 2, 2, "zz") { commitText("c", 1) }
        assertShows("ZZC", TextRange(3))
        assertEquals(listOf("zzc"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyTheModelCutsInOneTurnKeepsTheCaretAfterTheKey() {
        val model = Model("ab", atMostFour)
        changeThenEdit(model, 0, 0, "wxyz") { commitText("c", 1) }
        assertShows("cwxy", TextRange(1))
        assertEquals("cwxy", model.text)
        assertEquals(listOf("cwxyz"), model.proposals)
    }

    // The selection the edit left is carried into the model's value by the caret rule, so the next key goes where
    // the same edit made to the model's value would have put it.

    /** The "b" typed after the "a" of "ab" stays after the first "b", where the next key goes. */
    @Test
    fun aModelChangeThenAKeyInARunOfEqualLettersInOneTurnKeepsTheCaretAfterTheKey() {
        val model = Model("ab")
        changeThenEdit(model, 1, 1, "Zab") { commitText("b", 1) }
        assertShows("Zabb", TextRange(3))
        type("x")
        assertShows("Zabxb", TextRange(4))
        assertEquals(listOf("Zabb", "Zabxb"), model.proposals)
    }

    @Test
    fun aModelChangeThenABackspaceInARunOfEqualLettersInOneTurnKeepsTheCaretWhereItWent() {
        val model = Model("aab")
        changeThenEdit(model, 1, 1, "aabZ") { deleteSurroundingText(1, 0) }
        assertShows("abZ", TextRange(0))
        type("x")
        assertShows("xabZ", TextRange(1))
        assertEquals(listOf("abZ", "xabZ"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyThatLeavesTheCaretBeforeItInOneTurnKeepsTheCaretThere() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "zz") { commitText("c", 0) }
        assertShows("zzc", TextRange(2))
        type("x")
        assertShows("zzxc", TextRange(3))
        assertEquals(listOf("zzc", "zzxc"), model.proposals)
    }

    /** The batch is one edit, which leaves the caret at 1 of "abc", inside the part the model replaced with "zzzz". */
    @Test
    fun aModelChangeThenAKeyAndASelectionInsideWhatItChangedInOneBatchShowTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "zzzz") {
            beginBatchEdit()
            commitText("c", 1)
            setSelection(1, 1)
            endBatchEdit()
        }
        assertShows("zzzz", TextRange(4))
        assertEquals(emptyList<String>(), model.proposals)
    }

    // A selection set apart from the edit must have one place in the model's value, or the model's value wins.

    /** raf:cbf844b5d6. The selected "a" ends where the model added the "Z". */
    @Test
    fun aModelChangeThenAKeyAndASelectionEndingWhereItAddedTextInOneBatchShowTheModelsValue() {
        val model = Model("abc")
        changeThenEdit(model, 3, 3, "aZbc") {
            beginBatchEdit()
            commitText("x", 1)
            setSelection(0, 1)
            endBatchEdit()
        }
        assertShows("aZbc", TextRange(4))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyAndASelectionStartingWhereItAddedTextInOneBatchShowTheModelsValue() {
        val model = Model("abc")
        changeThenEdit(model, 0, 0, "aZbc") {
            beginBatchEdit()
            commitText("x", 1)
            setSelection(2, 3)
            endBatchEdit()
        }
        assertShows("aZbc", TextRange(0))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyAndASelectionEndingInsideWhatItReplacedInOneBatchShowTheModelsValue() {
        val model = Model("abcd")
        changeThenEdit(model, 4, 4, "aXYZd") {
            beginBatchEdit()
            commitText("x", 1)
            setSelection(0, 2)
            endBatchEdit()
        }
        assertShows("aXYZd", TextRange(5))
        assertEquals(emptyList<String>(), model.proposals)
    }

    /**
     * raf:b93a656826. The caret from before the backspace goes with it, before the "Z" the model added, so the next
     * backspace meets the "a" again.
     */
    @Test
    fun aModelChangeThenARefusedBackspaceBeforeTextItAddedInOneTurnRestoresTheCaretBeforeThatText() {
        val model = Model("ab", refuseAll)
        changeThenEdit(model, 1, 1, "aZb") { deleteSurroundingText(1, 0) }
        assertShows("aZb", TextRange(1))
        backspace()
        assertShows("aZb", TextRange(1))
        assertEquals(listOf("Zb", "Zb"), model.proposals)
    }

    @Test
    fun aModelChangeThenARefusedBackspaceAfterTextItAddedInOneTurnRestoresTheCaretAfterThatText() {
        val model = Model("ab", refuseAll)
        changeThenEdit(model, 2, 2, "aZb") { deleteSurroundingText(1, 0) }
        assertShows("aZb", TextRange(3))
        backspace()
        assertShows("aZb", TextRange(3))
        assertEquals(listOf("aZ", "aZ"), model.proposals)
    }

    // An edit made of text the model did not change is made to its value; one that touches what the model changed, or
    // several edits at once, leave the model's value, which the field shows with the selection mapped by the caret
    // rule, as for a change of the model's own.

    /** The typed regional indicator would make the model's "🇸" half of a flag, so it touches what the model changed. */
    @Test
    fun aModelChangeThenARegionalIndicatorThatJoinsTheModelsCharacterInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 0, 0, "🇸b") { commitText("🇺", 1) }
        assertShows("🇸b", TextRange(0))
        assertEquals("🇸b", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aModelChangeThenACombiningMarkRightAfterWhatItChangedInOneTurnShowsTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "ze") { commitText("\u0301", 1) }
        assertShows("ze", TextRange(2))
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aModelChangeThenACombiningMarkOnTextItDidNotChangeInOneTurnKeepsTheMark() {
        val model = Model("abc")
        changeThenEdit(model, 3, 3, "Zbc") { commitText("\u0301", 1) }
        assertShows("Zbc\u0301", TextRange(4))
        assertEquals(listOf("Zbc\u0301"), model.proposals)
    }

    /** raf:ba37047b04. The change list says the first "a" was deleted, before the "Z" the model put in. */
    @Test
    fun aModelChangeThenABackspaceOfTheFirstOfTwoEqualLettersInOneTurnKeepsTheModelsChange() {
        val model = Model("aab")
        changeThenEdit(model, 1, 1, "aZb") { deleteSurroundingText(1, 0) }
        assertShows("Zb", TextRange(0))
        type("x")
        assertShows("xZb", TextRange(1))
        assertEquals(listOf("Zb", "xZb"), model.proposals)
    }

    /** raf:ac69d9a818. A batch that makes two changes is several edits at once. */
    @Test
    fun aModelChangeThenTwoChangesInOneBatchShowTheModelsValue() {
        val model = Model("abc")
        changeThenEdit(model, 0, 0, "aZc") {
            beginBatchEdit()
            commitText("x", 1)
            setSelection(4, 4)
            commitText("y", 1)
            endBatchEdit()
        }
        assertShows("aZc", TextRange(0))
        assertEquals("aZc", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    /** Both changes, and the two taken as one, are in text the model did not change, but they are two edits. */
    @Test
    fun aModelChangeThenTwoChangesInOneBatchBeforeWhatItChangedShowTheModelsValue() {
        val model = Model("abcd")
        changeThenEdit(model, 0, 0, "abcZ") {
            beginBatchEdit()
            commitText("x", 1)
            setSelection(3, 3)
            commitText("y", 1)
            endBatchEdit()
        }
        assertShows("abcZ", TextRange(0))
        assertEquals("abcZ", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    // The model added "Z" between "a" and "b": the caret goes with the edit, after the "Z" for an edit after it and
    // before the "Z" for one before it.

    /** raf:7d1c904215. */
    @Test
    fun aModelChangeThenABackspaceAfterTextItAddedInOneTurnLeavesTheCaretAfterThatText() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "aZb") { deleteSurroundingText(1, 0) }
        assertShows("aZ", TextRange(2))
        type("x")
        assertShows("aZx", TextRange(3))
        assertEquals(listOf("aZ", "aZx"), model.proposals)
    }

    @Test
    fun aModelChangeThenABackspaceBeforeTextItAddedInOneTurnLeavesTheCaretBeforeThatText() {
        val model = Model("ab")
        changeThenEdit(model, 1, 1, "aZb") { deleteSurroundingText(1, 0) }
        assertShows("Zb", TextRange(0))
        type("x")
        assertShows("xZb", TextRange(1))
        assertEquals(listOf("Zb", "xZb"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyAfterTextItAddedInOneTurnLeavesTheCaretAfterTheKey() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "aZb") { commitText("c", 1) }
        assertShows("aZbc", TextRange(4))
        type("x")
        assertShows("aZbcx", TextRange(5))
        assertEquals(listOf("aZbc", "aZbcx"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyBeforeTextItAddedInOneTurnLeavesTheCaretAfterTheKey() {
        val model = Model("ab")
        changeThenEdit(model, 0, 0, "aZb") { commitText("c", 1) }
        assertShows("caZb", TextRange(1))
        type("x")
        assertShows("cxaZb", TextRange(2))
        assertEquals(listOf("caZb", "cxaZb"), model.proposals)
    }

    /** raf:e44ddd8c9b. The key goes before the "Z" the model added. */
    @Test
    fun aModelChangeThatAddsTextThenAKeyBeforeItInOneTurnMakesTheKeyToTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 1, 1, "abZ") { commitText("b", 1) }
        assertShows("abbZ", TextRange(2))
        type("x")
        assertShows("abxbZ", TextRange(3))
        assertEquals(listOf("abbZ", "abxbZ"), model.proposals)
    }

    /** raf:e44ddd8c9b. The key goes at the start of the part the model changed, which is before it. */
    @Test
    fun aModelChangeThenAKeyAtTheStartOfWhatItChangedInOneTurnMakesTheKeyToTheModelsValue() {
        val model = Model("aXa")
        changeThenEdit(model, 0, 0, "bXa") { commitText("a", 1) }
        assertShows("abXa", TextRange(1))
        assertEquals(listOf("abXa"), model.proposals)
    }

    /** raf:5f7d2b546b. The selected "bc" is part of what the model changed. */
    @Test
    fun aModelChangeThenAKeyOverASelectionItChangedInOneTurnShowsTheModelsValue() {
        val model = Model("abcd")
        changeThenEdit(model, 1, 3, "aXYZd") { commitText("q", 1) }
        assertShows("aXYZd", TextRange(1, 4))
        assertEquals("aXYZd", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    /** Without the pending write, "y" would be made to the model's value as "yZabcd". */
    @Test
    fun aWriteThenAModelChangeThenAKeyWithAPlaceInOneTurnShowTheModelsValue() {
        val model = Model("abcd")
        show(model)
        ui.runOnIdle {
            field.state.edit { append("W") }
            model.change("Zabcd")
            input.setSelection(0, 0)
            input.commitText("y", 1)
        }
        assertShows("Zabcd", TextRange(0))
        assertEquals("Zabcd", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    /** A clear and a model change both start from "ab", so there is no one text to make the key to. */
    private fun aWriteAndAModelChangeThenAKeyInOneTurnShowTheModelsValue(clearFirst: Boolean) {
        val model = Model("ab")
        show(model)
        ui.runOnIdle {
            if (clearFirst) field.state.clearText()
            model.change("zz")
            if (!clearFirst) field.state.clearText()
            input.commitText("x", 1)
        }
        assertShows("zz", TextRange(2))
        assertEquals("zz", model.text)
        assertEquals(emptyList<String>(), model.proposals)
    }

    @Test
    fun aClearThenAModelChangeThenAKeyInOneTurnShowTheModelsValue() =
        aWriteAndAModelChangeThenAKeyInOneTurnShowTheModelsValue(clearFirst = true)

    @Test
    fun aModelChangeThenAClearThenAKeyInOneTurnShowTheModelsValue() =
        aWriteAndAModelChangeThenAKeyInOneTurnShowTheModelsValue(clearFirst = false)

    @Test
    fun aModelChangeThenTwoKeysInOneTurnMakesBothToTheModelsValue() {
        val model = Model("ab")
        changeThenEdit(model, 2, 2, "zz") {
            commitText("c", 1)
            commitText("d", 1)
        }
        assertShows("zzcd", TextRange(4))
        assertEquals(listOf("zzc", "zzcd"), model.proposals)
    }

    @Test
    fun aModelChangeThenAKeyThenAnotherModelChangeInOneTurnShowsTheLastValue() {
        val model = Model("ab")
        show(model)
        select(2)
        ui.runOnIdle {
            model.change("zz")
            input.commitText("c", 1)
            model.change("yy")
        }
        assertShows("yy", TextRange(2))
        assertEquals("yy", model.text)
        assertEquals(listOf("zzc"), model.proposals)
    }

    // Three events in one turn after which the field's text and the model's value are both back where the effect last
    // saw them, and only the agreed text the key settled differs: a key, then a model change and a write in either
    // order, the write by the app or by undo. A key after both settles all three values itself, and without a key the
    // agreed text does not change.

    /** raf:0470111308. A later clear reaches the model, as the effect saw that the key moved the agreed text. */
    private fun aRoundTripAfterAKeyLeavesTheFieldAgreed(events: (Model) -> Unit) {
        val model = Model("ab")
        show(model)
        select(2)
        ui.runOnIdle {
            input.commitText("c", 1)
            events(model)
        }
        assertShows("ab", TextRange(2))
        ui.runOnIdle { field.state.clearText() }
        assertShows("", TextRange(0))
        assertEquals("", model.text)
        assertEquals(listOf("abc", ""), model.proposals)
    }

    @Test
    fun aKeyThenAModelChangeThenAWriteBackInOneTurnLeaveTheFieldAgreed() = aRoundTripAfterAKeyLeavesTheFieldAgreed {
        it.change("ab")
        field.state.edit { replace(0, length, "ab") }
    }

    @Test
    fun aKeyThenAWriteThenAModelChangeBackInOneTurnLeaveTheFieldAgreed() = aRoundTripAfterAKeyLeavesTheFieldAgreed {
        field.state.edit { replace(0, length, "ab") }
        it.change("ab")
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aKeyThenAnUndoThenAModelChangeBackInOneTurnLeaveTheFieldAgreed() = aRoundTripAfterAKeyLeavesTheFieldAgreed {
        field.state.undoState.undo()
        it.change("ab")
    }

    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun aKeyThenAModelChangeThenAnUndoInOneTurnLeaveTheFieldAgreed() = aRoundTripAfterAKeyLeavesTheFieldAgreed {
        it.change("ab")
        field.state.undoState.undo()
    }

    // Another model. The property form makes a state of its own for each property reference, in the composition that
    // gives it; the two-function form binds one model, and the app gives another one its own state with `key`.

    /** Runs once from a SideEffect placed after the remember call, in the next composition. */
    private var afterRemember: (() -> Unit)? = null

    private fun showEither(model: () -> Model) {
        ui.setContent {
            field = rememberOahuTextFieldState(model()::text)
            SideEffect { afterRemember?.also { afterRemember = null }?.invoke() }
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
    }

    /** The input connection the keyboard gets once the field restarts its input session. */
    private fun reconnect() = ui.runOnIdle {
        input = checkNotNull(composeView(ui.activity.window.decorView).onCreateInputConnection(EditorInfo()))
    }

    @Test
    fun boundReferencesToOneModelsPropertyAreEqualAndToTwoModelsAreNot() {
        val first = Model("same")
        val second = Model("same")
        val one: Any = first::text
        assertEquals(one, first::text)
        assertEquals(one.hashCode(), (first::text).hashCode())
        assertNotEquals(one, second::text)
    }

    @Test
    fun typingAndRecomposingKeepTheState() {
        val model = Model("")
        var count by mutableStateOf(0)
        ui.setContent {
            BasicText("$count")
            field = rememberOahuTextFieldState(model::text)
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        val kept = ui.runOnIdle { field }
        type("a")
        ui.runOnIdle { count++ }
        type("b")
        ui.runOnIdle { assertSame(kept, field) }
        assertShows("ab", TextRange(2))
        assertEquals(listOf("a", "ab"), model.proposals)
    }

    /**
     * The field keeps the focus and restarts its input session on the new state. The old input connection edits
     * nothing any more, and the keyboard's next key, on the new connection, is typed on the new model's text.
     */
    @Test
    fun aFieldGivenAnotherPropertyGetsAStateOfItsOwnAndKeepsTheFocus() {
        val first = Model("first")
        val second = Model("second", upper)
        var model by mutableStateOf(first)
        showEither { model }
        type("!")
        val old = ui.runOnIdle { field }
        val oldInput = input
        ui.runOnIdle { model = second }
        ui.runOnIdle { assertNotSame(old, field) }
        ui.onNodeWithTag("field").assertIsFocused()
        assertShows("second", TextRange(6))
        ui.runOnIdle { oldInput.commitText("x", 1) }
        reconnect()
        type("?")
        assertShows("SECOND?", TextRange(7))
        assertEquals(listOf("first!"), first.proposals)
        assertEquals(listOf("second?"), second.proposals)
        ui.runOnIdle { assertEquals("first!", old.state.text.toString()) }
    }

    /** The key arrives before the composition that gives the field the new property, so the old model takes it. */
    @Test
    fun aKeyBeforeTheSwitchingCompositionGoesToTheOldModel() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle {
            model = second
            input.commitText("!", 1)
        }
        assertShows("second", TextRange(6))
        assertEquals(listOf("first!"), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    /**
     * raf:73774bb043. A key in the switching composition, after the new state is remembered and before its effect
     * runs, reaches the old state through the input connection the keyboard still holds: the old model takes it, and
     * nothing of the old model's text reaches the new one.
     */
    @Test
    fun aKeyInsideTheSwitchingCompositionGoesToTheOldModel() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle {
            afterRemember = { input.commitText("!", 1) }
            model = second
        }
        assertShows("second", TextRange(6))
        assertEquals("second", second.text)
        assertEquals(emptyList<String>(), second.proposals)
        assertEquals(listOf("first!"), first.proposals)
        reconnect()
        type("?")
        assertEquals(listOf("second?"), second.proposals)
    }

    @Test
    fun aKeyAfterTheSwitchGoesToTheNewModel() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle { model = second }
        reconnect()
        type("!")
        assertShows("second!", TextRange(7))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(listOf("second!"), second.proposals)
    }

    /**
     * raf:6494d55e31. The new model takes the very text the old one and the field agreed on, in the switching
     * composition: the new state's effect still sees it as the new model's change, and a later clear reaches it.
     */
    @Test
    fun aNewModelThatTakesTheOldModelsTextAsTheFieldSwitchesIsShownAndCleared() {
        val first = Model("a")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        type("b")
        assertShows("ab", TextRange(2))
        ui.runOnIdle {
            afterRemember = { second.change("ab") }
            model = second
        }
        assertShows("ab", TextRange(2))
        ui.runOnIdle { field.state.clearText() }
        assertShows("", TextRange(0))
        assertEquals("", second.text)
        assertEquals(listOf(""), second.proposals)
        assertEquals(listOf("ab"), first.proposals)
    }

    /**
     * raf:0d747f5ff2. A composition on the old model's text ends with the old state: the new state has none, and the
     * keyboard's next commit, after the session restarts, inserts at the caret of the new model's text.
     */
    @Test
    fun aCompositionOnTheOldModelDoesNotReachTheNewOne() {
        val first = Model("")
        val second = Model("ni")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle { input.setComposingText("ni", 1) }
        ui.runOnIdle { assertEquals(TextRange(0, 2), field.state.composition) }
        ui.runOnIdle { model = second }
        ui.runOnIdle { assertNull(field.state.composition) }
        reconnect()
        ui.runOnIdle { input.commitText("你", 1) }
        assertShows("ni你", TextRange(3))
        assertEquals(listOf("ni你"), second.proposals)
        assertEquals(listOf("ni"), first.proposals)
    }

    @Test
    fun aSwitchThenTheNewModelsChangeInOneTurnShowsTheChange() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle {
            model = second
            second.change("changed")
        }
        assertShows("changed", TextRange(7))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    /** The undo history is the old state's, so undo after a switch has nothing to undo. */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun undoAfterASwitchBringsBackNothingOfTheOldModel() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        type("!")
        ui.runOnIdle { model = second }
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            field.state.undoState.undo()
        }
        assertShows("second", TextRange(6))
        assertEquals(emptyList<String>(), second.proposals)
        reconnect()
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
        showEither { model }
        type("b")
        ui.runOnIdle { model = second }
        ui.runOnIdle {
            assertEquals(false, field.state.undoState.canUndo)
            field.state.undoState.undo()
        }
        assertShows("ab", TextRange(2))
        assertEquals(emptyList<String>(), second.proposals)
    }

    @Test
    fun aFieldGivenAnotherModelWithTheSameValueProposesALaterClearToIt() {
        val first = Model("same")
        val second = Model("same")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle { model = second }
        ui.runOnIdle { field.state.clearText() }
        assertShows("", TextRange(0))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(listOf(""), second.proposals)
    }

    /**
     * A clear button that also selects the next record: the clear is written to the old state, and its effect sees it
     * before the composition that gives the field the new property, so the old model takes it, in either order.
     */
    private fun clearAndSwitchInOneTurn(clearFirst: Boolean) {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle {
            val old = field
            if (clearFirst) old.state.clearText()
            model = second
            if (!clearFirst) old.state.clearText()
        }
        assertShows("second", TextRange(6))
        assertEquals(listOf(""), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    @Test
    fun aClearThenASwitchInOneTurnClearsTheOldModel() = clearAndSwitchInOneTurn(clearFirst = true)

    @Test
    fun aSwitchThenAClearOfTheOldStateInOneTurnClearsTheOldModel() = clearAndSwitchInOneTurn(clearFirst = false)

    /**
     * A write to the old state once the switching composition runs is seen by no effect: the old state's effect ends
     * with that composition. Nothing is proposed, as for any field that leaves the composition.
     */
    @Test
    fun aWriteToTheOldStateInTheSwitchingCompositionIsProposedToNoModel() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        showEither { model }
        ui.runOnIdle {
            val old = field
            afterRemember = { old.state.clearText() }
            model = second
        }
        assertShows("second", TextRange(6))
        assertEquals(emptyList<String>(), first.proposals)
        assertEquals(emptyList<String>(), second.proposals)
    }

    /**
     * Without `key`, functions of another model are a change of the one model the state binds: its value is shown as
     * the model's change, and the history is kept, so undo proposes the earlier model's text to the new one.
     */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun functionsOfAnotherModelWithoutKeyAreAChangeOfTheBoundModel() {
        val first = Model("first")
        val second = Model("second", upper)
        var model by mutableStateOf(first)
        ui.setContent {
            val current = model
            field = rememberOahuTextFieldState({ current.text }, { current.text = it })
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        type("!")
        val kept = ui.runOnIdle { field }
        ui.runOnIdle { model = second }
        assertShows("second", TextRange(6))
        ui.runOnIdle {
            assertSame(kept, field)
            field.state.undoState.undo()
        }
        assertShows("FIRST!", TextRange(6))
        assertEquals(listOf("first!"), first.proposals)
        assertEquals(listOf("first!"), second.proposals)
    }

    /**
     * With `key` around the call, another model gets a state of its own, as the property form does: the field keeps
     * the focus, a key in the switching composition goes to the old model, and undo has nothing of the old model's.
     */
    @OptIn(ExperimentalFoundationApi::class)
    @Test
    fun functionsOfAnotherModelUnderKeyGetAStateOfTheirOwn() {
        val first = Model("first")
        val second = Model("second")
        var model by mutableStateOf(first)
        ui.setContent {
            val current = model
            field = key(current) { rememberOahuTextFieldState({ current.text }, { current.text = it }) }
            SideEffect { afterRemember?.also { afterRemember = null }?.invoke() }
            BasicTextField(field.state, Modifier.testTag("field"), inputTransformation = field.inputTransformation)
        }
        focus()
        type("!")
        val old = ui.runOnIdle { field }
        ui.runOnIdle {
            afterRemember = { input.commitText("?", 1) }
            model = second
        }
        ui.runOnIdle {
            assertNotSame(old, field)
            assertEquals(false, field.state.undoState.canUndo)
        }
        ui.onNodeWithTag("field").assertIsFocused()
        assertShows("second", TextRange(6))
        reconnect()
        type(".")
        assertShows("second.", TextRange(7))
        assertEquals(listOf("first!", "first!?"), first.proposals)
        assertEquals(listOf("second."), second.proposals)
    }

    // A half of a surrogate pair of the text from before the edit that the edit left unpaired is removed too. A
    // keyboard's deleteSurroundingText counts UTF-16 units, so a backspace after an emoji removes only its second half.

    @Test
    fun aBackspaceAfterAnEmojiTakesItsWholeSurrogatePair() {
        val model = Model("a👍")
        show(model)
        select(3)
        backspace()
        assertShows("a", TextRange(1))
        assertEquals(listOf("a"), model.proposals)
    }

    @Test
    fun aForwardDeleteBeforeAnEmojiTakesItsWholeSurrogatePair() {
        val model = Model("👍a")
        show(model)
        select(0)
        forwardDelete()
        assertShows("a", TextRange(0))
        assertEquals(listOf("a"), model.proposals)
    }

    /** The backspace takes the skin tone's whole pair, and leaves the thumb: how much it takes is the keyboard's. */
    @Test
    fun aBackspaceAfterAnEmojiWithASkinToneTakesTheToneWhole() {
        val model = Model("a👍🏽")
        show(model)
        select(5)
        backspace()
        assertShows("a👍", TextRange(3))
        assertEquals(listOf("a👍"), model.proposals)
    }

    @Test
    fun aDeletionOfThreeUnitsAfterAnEmojiWithASkinToneTakesTheWholeEmoji() {
        val model = Model("a👍🏽")
        show(model)
        select(5)
        ui.runOnIdle { input.deleteSurroundingText(3, 0) }
        assertShows("a", TextRange(1))
        assertEquals(listOf("a"), model.proposals)
    }

    /** Compose lets the caret sit between the two halves of a pair; a key typed there replaces the pair. */
    @Test
    fun aKeyTypedBetweenTheHalvesOfAPairTakesThePair() {
        val model = Model("a👍b")
        show(model)
        select(2)
        type("x")
        assertShows("axb", TextRange(2))
        assertEquals(listOf("axb"), model.proposals)
    }

    @Test
    fun aKeyTypedOverASelectionThatStartsBetweenTheHalvesOfAPairTakesThePair() {
        val model = Model("a👍b")
        show(model)
        select(2, 4)
        type("x")
        assertShows("ax", TextRange(2))
        assertEquals(listOf("ax"), model.proposals)
    }

    @Test
    fun aRefusedBackspaceAfterAnEmojiIsProposedOnceAsTheWholePair() {
        val model = Model("a👍", refuseAll)
        show(model)
        select(3)
        backspace()
        assertShows("a👍", TextRange(3))
        assertEquals(listOf("a"), model.proposals)
    }

    /** Only pairs of the text from before the edit count: the model's own lone half stays. */
    @Test
    fun aKeyAfterALoneHalfTheModelHoldsLeavesIt() {
        val model = Model("a\uD83D")
        show(model)
        select(2)
        type("b")
        assertShows("a\uD83Db", TextRange(3))
        assertEquals(listOf("a\uD83Db"), model.proposals)
    }

    @Test
    fun aPairCommittedAsTwoHalvesIsProposedHalfByHalf() {
        val model = Model("")
        show(model)
        type("\uD83D", "\uDC4D")
        assertShows("👍", TextRange(2))
        assertEquals(listOf("\uD83D", "👍"), model.proposals)
    }

    @Test
    fun aDeletionInCodePointsAfterAnEmojiIsProposedAsItIs() {
        val model = Model("a👍")
        show(model)
        select(3)
        ui.runOnIdle { input.deleteSurroundingTextInCodePoints(1, 0) }
        assertShows("a", TextRange(1))
        assertEquals(listOf("a"), model.proposals)
    }

    /** Runs [edit] as one batch of the keyboard's, in one edit of the field. */
    private fun batch(edit: InputConnection.() -> Unit) = ui.runOnIdle {
        input.beginBatchEdit()
        input.edit()
        input.endBatchEdit()
    }

    /** Two changes far apart, each splitting its own pair: the half each leaves unpaired is removed. */
    @Test
    fun twoDeletionsInOneBatchThatEachSplitAPairTakeBothPairs() {
        val model = Model("👍a👍")
        show(model)
        batch {
            setSelection(5, 5)
            deleteSurroundingText(1, 0)
            setSelection(1, 1)
            deleteSurroundingText(0, 1)
        }
        assertShows("a", TextRange(0))
        assertEquals(listOf("a"), model.proposals)
    }

    /** The two stray halves are next to each other, between the two changes, and both go. */
    @Test
    fun twoDeletionsInOneBatchThatLeaveTwoStrayHalvesSideBySideTakeBothPairs() {
        val model = Model("👍👍")
        show(model)
        batch {
            setSelection(4, 4)
            deleteSurroundingText(1, 0)
            setSelection(0, 0)
            deleteSurroundingText(0, 1)
        }
        assertShows("", TextRange(0))
        assertEquals(listOf(""), model.proposals)
    }

    /** Taking the pair makes the key's change touch the deletion after it, and the two become one. */
    @Test
    fun aKeyBetweenTheHalvesOfAPairAndADeletionJustAfterItInOneBatchTakeThePair() {
        val model = Model("👍b")
        show(model)
        batch {
            setSelection(1, 1)
            commitText("x", 1)
            setSelection(4, 4)
            deleteSurroundingText(1, 0)
        }
        assertShows("x", TextRange(1))
        assertEquals(listOf("x"), model.proposals)
    }

    /** Both halves are gone already, so nothing more is taken: the "a" stays. */
    @Test
    fun twoBackspacesInOneBatchThatDeleteBothHalvesOfAPairTakeNothingMore() {
        val model = Model("a👍")
        show(model)
        select(3)
        batch {
            deleteSurroundingText(1, 0)
            deleteSurroundingText(1, 0)
        }
        assertShows("a", TextRange(1))
        assertEquals(listOf("a"), model.proposals)
    }

    /** The widened backspace is made to the model's value by the rule for an edit after a model's change. */
    @Test
    fun aModelChangeThenABackspaceAfterAnEmojiInOneTurnTakesTheWholePairFromTheModelsValue() {
        val model = Model("a👍")
        changeThenEdit(model, 3, 3, "za👍") { deleteSurroundingText(1, 0) }
        assertShows("za", TextRange(2))
        type("x")
        assertShows("zax", TextRange(3))
        assertEquals(listOf("za", "zax"), model.proposals)
    }

    // Compose reports a change by the units it changed, so a pair the edit leaves whole, or makes whole, is left as
    // it is: only a half that the edit left unpaired is removed.

    /** A key typed between the halves of a pair and deleted again in one batch leaves the pair whole. */
    @Test
    fun aKeyTypedBetweenTheHalvesOfAPairAndDeletedInOneBatchLeavesThePair() {
        val model = Model("a👍b")
        show(model)
        batch {
            setSelection(2, 2)
            commitText("x", 1)
            deleteSurroundingText(1, 0)
        }
        assertShows("a👍b", TextRange(2))
        assertEquals(emptyList<String>(), model.proposals)
    }

    /** The empty change left between the halves takes nothing, and the key after it is proposed. */
    @Test
    fun aKeyTypedBetweenTheHalvesOfAPairAndDeletedThenAKeyAtTheEndInOneBatchLeavesThePair() {
        val model = Model("a👍b")
        show(model)
        batch {
            setSelection(2, 2)
            commitText("x", 1)
            deleteSurroundingText(1, 0)
            setSelection(4, 4)
            commitText("!", 1)
        }
        assertShows("a👍b!", TextRange(5))
        assertEquals(listOf("a👍b!"), model.proposals)
    }

    /** Compose reports only the low half as changed, as both emoji start with U+D83D: the high half is kept. */
    @Test
    fun anEmojiCommittedOverAnotherThatSharesItsHighHalfIsProposedWhole() {
        val model = Model("👍")
        show(model)
        select(0, 2)
        type("😀")
        assertShows("😀", TextRange(2))
        assertEquals(listOf("😀"), model.proposals)
    }

    @Test
    fun anEmojiComposedOverAnotherThatSharesItsHighHalfIsProposedWhole() {
        val model = Model("")
        show(model)
        ui.runOnIdle { input.setComposingText("👍", 1) }
        ui.runOnIdle { input.setComposingText("😀", 1) }
        ui.runOnIdle { input.finishComposingText() }
        assertShows("😀", TextRange(2))
        assertEquals(listOf("👍", "😀"), model.proposals)
    }

    @Test
    fun anEmojiCommittedOverAnotherBetweenLettersIsProposedWhole() {
        val model = Model("a👍b")
        show(model)
        select(1, 3)
        type("😀")
        assertShows("a😀b", TextRange(3))
        assertEquals(listOf("a😀b"), model.proposals)
    }

    /** The two halves left, of two pairs, make "😀": a valid text, proposed as it is. */
    @Test
    fun aDeletionOfTheHalvesBetweenTwoEmojiThatLeavesAValidTextIsProposedAsItIs() {
        val model = Model("👍😀")
        show(model)
        select(1, 3)
        type("")
        assertShows("😀", TextRange(1))
        assertEquals(listOf("😀"), model.proposals)
    }

    /** The low half deleted and committed again in one batch makes the pair whole: the text is as before. */
    @Test
    fun aLowHalfDeletedAndCommittedAgainInOneBatchProposesNothing() {
        val model = Model("a👍b")
        show(model)
        batch {
            setSelection(3, 3)
            deleteSurroundingText(1, 0)
            commitText("\uDC4D", 1)
        }
        assertShows("a👍b", TextRange(3))
        assertEquals(emptyList<String>(), model.proposals)
    }
}
