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
 * field shows that text in the same edit, with the caret where it was relative to the text around it. A change the
 * model makes on its own is shown at once, focused or not.
 *
 * Get one from [rememberOahuTextFieldState]. The state is remembered, not saved: when a screen is created again, the
 * model is the source of the text.
 */
@Stable
public class OahuTextFieldState internal constructor(value: () -> String, propose: (String) -> Unit) {
    internal var value: () -> String by mutableStateOf(value)
    internal var propose: (String) -> Unit by mutableStateOf(propose)

    /**
     * The text field's own state: its text, which is the model's value, its selection and its undo history. Undo runs
     * no input transformation, so it restores an earlier text without proposing it, and the next edit proposes the
     * text then shown.
     */
    public val state: TextFieldState = TextFieldState(Snapshot.withoutReadObservation(value))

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
    }

    /** Shows the model's value [settled] if the field shows another text. */
    internal fun show(settled: String) {
        val shown = state.text.toString()
        if (shown != settled) state.edit { replaceWith(shown, settled) }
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
 * gives each edit the user makes to [propose]. [propose] settles the edit before it returns, as a generated model's
 * setter does on Android: [value] then returns what the model settled on. The latest [value] and [propose] are used,
 * so a field passed another model's property shows that model's value.
 */
@Composable
public fun rememberOahuTextFieldState(value: () -> String, propose: (String) -> Unit): OahuTextFieldState {
    val field = remember { OahuTextFieldState(value, propose) }
    SideEffect {
        field.value = value
        field.propose = propose
    }
    LaunchedEffect(field) { snapshotFlow { field.value() }.collect(field::show) }
    return field
}

/**
 * Remembers an [OahuTextFieldState] bound to [property], an editable of a generated model such as `model::name`: the
 * field shows the property's value and each edit the user makes sets it.
 */
@Composable
public fun rememberOahuTextFieldState(property: KMutableProperty0<String>): OahuTextFieldState =
    rememberOahuTextFieldState(property::get, property::set)
