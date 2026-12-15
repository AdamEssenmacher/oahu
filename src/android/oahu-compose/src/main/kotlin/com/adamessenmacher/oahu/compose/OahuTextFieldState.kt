package com.adamessenmacher.oahu.compose

import androidx.compose.foundation.ExperimentalFoundationApi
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
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.ui.text.TextRange
import kotlin.reflect.KMutableProperty0

/**
 * A text field's state bound to a model's editable text: pass [state] and [inputTransformation] to a state-based text
 * field, such as `OutlinedTextField(state = name.state, inputTransformation = name.inputTransformation)`. The field
 * shows the value the model settled on. Each edit the user makes is proposed to the model as it is made, during a
 * composition too, and when the model settles on another text, because it changed the proposal or refused it, the
 * field shows that text in the same edit, with the caret where it was relative to the text around it. A text written to
 * [state] past the input transformation, by undo or by the app's own code, is proposed right after it is written, and
 * the field then shows what the model settled on. A change the model makes on its own is shown at once, focused or not.
 *
 * Get one from [rememberOahuTextFieldState]. The state is remembered, not saved: when a screen is created again, the
 * model is the source of the text.
 */
@Stable
public class OahuTextFieldState internal constructor(value: () -> String, propose: (String) -> Unit, source: Any?) {
    internal var value: () -> String by mutableStateOf(value)
    private var propose: (String) -> Unit = propose
    private var source: Any? = source

    /**
     * The text the field and the model last agreed on, or null after the field was given another model and before it
     * shows that model's value. A field's text other than this, while the model's value is this, was written past the
     * input transformation. Read and written on the UI thread only.
     */
    private var agreed: String? = Snapshot.withoutReadObservation(value)

    /** Whether the field was given another model whose value it does not show yet, so its history is still to clear. */
    private var switched = false

    /**
     * The text field's own state: its text, which is the model's value, its selection and its undo history. A text
     * written here by undo or redo, or by the app, such as `state.clearText()` for a clear button, is proposed right
     * after it is written, and the field then shows what the model settled on. The undo history holds the changes
     * made while the field shows one model: it is cleared when the field is given another model, once it shows that
     * model's value, so undo never brings back one model's text into another.
     */
    public val state: TextFieldState = TextFieldState(agreed.orEmpty())

    /**
     * Proposes each change the user makes to the text, then shows the model's value in its place if it differs. A call
     * in which only the selection or the composition changed proposes nothing.
     */
    public val inputTransformation: InputTransformation = InputTransformation { settle() }

    private fun TextFieldBuffer.settle() {
        val typed = asCharSequence().toString()
        if (originalText.contentEquals(typed)) return
        propose(typed)
        val settled = value()
        if (settled != typed) replaceWith(typed, settled)
        // The field now shows the model's value. Agreeing on it here, not when the effect next runs, keeps a model
        // change or an app's write made before the effect runs from being judged against the text before this edit.
        agreed = settled
    }

    /**
     * Takes the latest functions. Another [source], or for functions without one another value, means another model:
     * the field agrees with it only if it already shows its value, so it shows that model's value and proposes nothing
     * of the old one's to it, and its undo history is cleared once it shows that value.
     */
    internal fun update(value: () -> String, propose: (String) -> Unit, source: Any?) {
        Snapshot.withoutReadObservation {
            val another = if (source != null || this.source != null) source != this.source else value() != this.value()
            if (another) {
                val shown = value().takeIf { it == state.text.toString() }
                agreed = shown
                if (shown != null) clearHistory() else switched = true
            }
        }
        this.value = value
        this.propose = propose
        this.source = source
    }

    /**
     * Brings the field's text [shown] and the model's value [settled] together: equal, they are agreed; a model's value
     * other than the agreed text wins, as the model changed or is another one; otherwise the field's text was written
     * past the input transformation, so it is proposed and the field shows what the model settled on.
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
        // After a switch the agreed text is null, so one of the first two branches ran: the field shows the new value.
        if (switched) {
            switched = false
            clearHistory()
        }
    }

    // UndoState is experimental in Compose foundation. Only clearHistory is used, and nothing experimental is public.
    @OptIn(ExperimentalFoundationApi::class)
    private fun clearHistory() = state.undoState.clearHistory()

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
 * Android: [value] then returns what the model settled on. The latest [value] and [propose] are used; when the new
 * [value] returns another text than the one it replaces, the field takes it for another model, shows its value and
 * clears its undo history. These functions tell another model only by its value: given functions of a model whose
 * value equals the one shown, the field keeps its history, and undo can then propose the earlier model's texts to the
 * new one. Bind a property with the other overload, or give each model its own field with `key`, where that matters.
 */
@Composable
public fun rememberOahuTextFieldState(value: () -> String, propose: (String) -> Unit): OahuTextFieldState =
    rememberOahuTextFieldState(value, propose, source = null)

/**
 * Remembers an [OahuTextFieldState] bound to [property], an editable of a generated model such as `model::name`: the
 * field shows the property's value and each edit sets it. Another property, or the same one of another model, is
 * another model: the field shows its value.
 */
@Composable
public fun rememberOahuTextFieldState(property: KMutableProperty0<String>): OahuTextFieldState =
    rememberOahuTextFieldState(property::get, property::set, source = property)

@Composable
private fun rememberOahuTextFieldState(value: () -> String, propose: (String) -> Unit, source: Any?): OahuTextFieldState {
    val field = remember { OahuTextFieldState(value, propose, source) }
    SideEffect { field.update(value, propose, source) }
    LaunchedEffect(field) {
        snapshotFlow { field.state.text.toString() to field.value() }.collect { (shown, settled) ->
            field.reconcile(shown, settled)
        }
    }
    return field
}
