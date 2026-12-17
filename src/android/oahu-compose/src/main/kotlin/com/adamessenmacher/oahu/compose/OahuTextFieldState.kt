package com.adamessenmacher.oahu.compose

import androidx.compose.foundation.text.input.InputTransformation
import androidx.compose.foundation.text.input.TextFieldBuffer
import androidx.compose.foundation.text.input.TextFieldState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.ui.text.TextRange
import kotlin.reflect.KMutableProperty0

/**
 * A text field's state bound to a model's editable text: pass [state] and [inputTransformation] to a state-based text
 * field, such as `OutlinedTextField(state = name.state, inputTransformation = name.inputTransformation)`. The field
 * shows the value the model settled on. Each edit the user makes is proposed to the model as it is made, during a
 * composition too, and when the model settles on another text, the field shows that text in the same edit. If the model
 * settled back on the text from before the edit, as when it refused it, the caret stays where the edit put it when the
 * edit moved it forward, the typed text up to it starts the settled text, and it is between two graphemes of that text,
 * as for "0" typed at the start of "0000" that a model keeps at 4 characters; otherwise it goes to the end of the
 * selection from before the edit, and nothing stays selected. So a refused key equal to the character after the caret
 * steps over it. If the model settled on another text, the caret keeps its place relative to the text around it, by
 * [TextDifference.map]. A model that adds text back at once, as "12" to "12/", makes a backspace after the added text
 * do nothing, as that settles back on the text from before it: such a model handles that deletion itself, or adds the
 * text only with the next key. A text written to [state] past the input transformation, by undo or by the app's own
 * code, is proposed once the code that wrote it has run, and the field then shows what the model settled on. A change
 * the model makes on its own is shown at once, focused or not.
 *
 * Get one from [rememberOahuTextFieldState]. One state binds one model: its text, undo history and composition are that
 * model's. The state is remembered, not saved: when a screen is created again, the model is the source of the text.
 */
@Stable
public class OahuTextFieldState internal constructor(value: () -> String, propose: (String) -> Unit) {
    internal var value: () -> String by mutableStateOf(value)
    private var propose: (String) -> Unit = propose

    /** The model's value when the state is made, read without subscribing the composition that makes it. */
    private val initial: String = Snapshot.withoutReadObservation(value)

    /**
     * The text the field and the model last agreed on. A field's text other than this, while the model's value is
     * this, was written past the input transformation. It is snapshot state, which the effect observes with the two
     * texts: a key settles it inside the input transformation, and the field's text and the model's value can both
     * come back to what the effect last saw in the same turn, so only this shows that the effect has more to do. Read
     * and written on the UI thread only.
     */
    internal var agreed: String by mutableStateOf(initial)
        private set

    /**
     * The text field's own state: its text, which is the model's value, its selection and its undo history. A text
     * written here by undo or redo, or by the app, such as `state.clearText()` for a clear button, is proposed once the
     * code that wrote it has run, and the field then shows what the model settled on.
     */
    public val state: TextFieldState = TextFieldState(initial)

    /**
     * Proposes each change the user makes to the text, then shows the model's value in its place if it differs. When
     * the model settled back on the text from before the edit, the caret stays where the edit put it if the edit moved
     * it forward, the typed text up to it starts the settled text and it is between two of that text's graphemes, and
     * goes to the end of the selection from before the edit otherwise; when it settled on another text, the selection
     * is mapped by [TextDifference.map]. A call in which only the selection or the composition changed proposes
     * nothing.
     */
    public val inputTransformation: InputTransformation = InputTransformation { settle() }

    private fun TextFieldBuffer.settle() {
        val typed = asCharSequence().toString()
        if (originalText.contentEquals(typed)) return
        propose(typed)
        val settled = value()
        if (originalText.contentEquals(settled)) {
            // The model settled back on the text from before the edit. If the edit moved the caret forward, the typed
            // text up to it starts the settled text, and it is between two graphemes of that text, the caret stays
            // there: a key a length limit cut, as "0" typed at the start of "0000" kept at 4 characters, moves the
            // caret over the "0" it equals, and "👍" typed before "👍🏽" does not end inside it. Otherwise the
            // caret goes to the end of the selection from before the edit, collapsed: where a plain caret was, and
            // after a selected range. That the model refused a key typed over a selection cannot be told from its
            // normalizing the key back to the replaced text, as an upper-casing model does for "a" typed over "A", so
            // nothing stays selected, and the next key goes after it. TextDifference.map is not used: deleting the
            // first "ab" of "abab" maps to 0.
            val caret = selection.max
            val kept = caret > originalSelection.min && settled.startsWith(typed.substring(0, caret)) &&
                isGraphemeBoundary(caret, settled)
            val end = if (kept) caret else originalSelection.max
            replace(0, length, settled)
            selection = TextRange(end)
        } else if (settled != typed) {
            replaceWith(typed, settled)
        }
        // The field now shows the model's value. Agreeing on it here, not when the effect next runs, keeps a model
        // change or an app's write made before the effect runs from being judged against the text before this edit.
        agreed = settled
    }

    /** Whether UTF-16 offset [offset] of [text] is between two of its graphemes, or at either end. */
    private fun isGraphemeBoundary(offset: Int, text: String): Boolean {
        if (offset == text.length) return true
        val units = graphemes(text)
        return TextDifference.utf16(TextDifference.units(offset, units), units) == offset
    }

    /** Takes the latest functions of the model this state binds. */
    internal fun update(value: () -> String, propose: (String) -> Unit) {
        this.value = value
        this.propose = propose
    }

    /**
     * Brings the field's text [shown] and the model's value [settled] together: equal, they are agreed; a model's value
     * other than the agreed text wins, as the model changed; otherwise the field's text was written past the input
     * transformation, so it is proposed and the field shows what the model settled on.
     */
    internal fun reconcile(shown: String, settled: String) {
        when {
            shown == settled -> agreed = shown
            settled != agreed -> show(shown, settled)
            else -> {
                propose(shown)
                show(shown, value())
            }
        }
    }

    /** Shows the model's value [settled] in place of [shown], and agrees on it. */
    private fun show(shown: String, settled: String) {
        if (shown != settled) state.edit { replaceWith(shown, settled) }
        agreed = settled
    }

    /** Replaces this buffer's text [x] with [y], and maps the selection by [TextDifference.map]. */
    private fun TextFieldBuffer.replaceWith(x: String, y: String) {
        val mapped = TextDifference.map(selection, graphemes(x), graphemes(y))
        replace(0, length, y)
        selection = mapped
    }
}

/**
 * Remembers an [OahuTextFieldState] that shows [value], read again whenever the snapshot state it reads changes, and
 * gives each edit to [propose]. [propose] settles the edit before it returns, as a generated model's setter does on
 * Android: [value] then returns what the model settled on. The state binds one model, and the latest [value] and
 * [propose] are used: a value other than the one shown is a change of that model's, shown as one, with the undo history
 * kept. These functions cannot tell that they belong to another model, so give each model its own state, the usual
 * Compose way: `val name = key(recordId) { rememberOahuTextFieldState(...) }`. The field that takes it keeps the focus.
 * The property overload does this itself.
 */
@Composable
public fun rememberOahuTextFieldState(value: () -> String, propose: (String) -> Unit): OahuTextFieldState {
    val field = remember { OahuTextFieldState(value, propose) }
    SideEffect { field.update(value, propose) }
    Reconcile(field)
    return field
}

/**
 * Remembers an [OahuTextFieldState] bound to [property], an editable of a generated model such as `model::name`: the
 * field shows the property's value and each edit sets it. Another property, or the same one of another model, gets a
 * state of its own in the composition that gives it, which shows its value with the caret at the end and has no undo
 * history: nothing of the old model's text, history or composition reaches the new one.
 */
@Composable
public fun rememberOahuTextFieldState(property: KMutableProperty0<String>): OahuTextFieldState {
    // A bound reference is equal to another of the same property and an equal receiver, and a generated model is
    // equal only to itself, so the same model's property keeps the state across recompositions and another's makes one.
    val field = remember(property) { OahuTextFieldState(property::get, property::set) }
    Reconcile(field)
    return field
}

/**
 * Remembers an [OahuTextFieldState] bound to the text of [row], a row of a keyed list such as `model.answers`: the field
 * shows [text] of the row in [rows] whose [key] is the key of [row], and gives each edit to [propose], which calls the
 * view model's method that replaces the row, as `model.setText(AnswerText(answer.key, it))`. The method replaces the
 * row before it returns, as a generated model's method does on Android, so the row found in [rows] then has the settled
 * text. The row is found in [rows] at each read, not taken from [row]: [row] is the row of the last composition, and
 * until the next one its text is that from before the edit, which the state would take for a refusal of it.
 *
 * Once the list has no row of that key, the field shows the text of [row] as last composed, and an edit is proposed to
 * nothing, so nothing typed reaches the view model or a row the list gains later with the same key. The state belongs to
 * the key of [row]: a row of another key gets a state of its own in the composition that gives it, as for the property
 * overload, even in a list the app does not key. The latest [rows], [key], [text] and [propose] are used. Each read
 * searches [rows] from the start.
 */
@Composable
public fun <T> rememberOahuTextFieldState(
    row: T,
    rows: () -> List<T>,
    key: (T) -> String,
    text: (T) -> String,
    propose: (String) -> Unit,
): OahuTextFieldState {
    val rowKey = key(row)
    // The parameter named key hides Compose's key, so the call names it in full.
    return androidx.compose.runtime.key(rowKey) {
        // Snapshot state, so a gone row's field shows the row as last composed even when only that composition
        // changed it: the state's effect reads the row through value only while the list has no row of this key.
        val drawn by rememberUpdatedState(row)
        val find = { now: List<T> -> now.indexOfFirst { key(it) == rowKey } }
        rememberOahuTextFieldState(
            {
                val now = rows()
                val index = find(now)
                text(if (index >= 0) now[index] else drawn)
            },
            { if (find(rows()) >= 0) propose(it) },
        )
    }
}

/**
 * Brings [field]'s text and its model's value together whenever either changes or the agreed text does, while [field]
 * is composed. A pass that agrees writes the agreed text, so it runs at most one more pass, which finds them equal.
 */
@Composable
private fun Reconcile(field: OahuTextFieldState) {
    LaunchedEffect(field) {
        snapshotFlow { Triple(field.state.text.toString(), field.value(), field.agreed) }.collect { (shown, settled) ->
            field.reconcile(shown, settled)
        }
    }
}
