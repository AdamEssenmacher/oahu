package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.TextFieldLineLimits
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.semantics.*
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.rememberOahuTextFieldState

// One visible editor owns the decision to leave. A newer request replaces the pending destination.
internal class TaskEditing {
    var task by mutableStateOf<TaskDetailViewModel?>(null)
        private set
    var inline by mutableStateOf(false)
        private set
    var pending by mutableStateOf<(() -> Unit)?>(null)
        private set

    fun begin(model: TaskDetailViewModel, inPlace: Boolean) {
        model.beginEdit()
        inline = inPlace
        task = model
    }

    fun leave(action: () -> Unit = {}) {
        val model = task ?: return action()
        pending = action
        if (model.phase != EditPhase.Saving && !model.hasChanges) finish()
    }

    fun keepEditing() { pending = null }

    fun finish() {
        val next = pending
        pending = null
        task?.let { if (it.phase != EditPhase.Saved) it.discard() }
        task = null
        inline = false
        next?.invoke()
    }
}

internal val LocalEditing = staticCompositionLocalOf<TaskEditing> { error("Missing gallery navigation") }

@Composable
fun TaskDetailViewModelScreen(model: TaskDetailViewModel) {
    if (LocalSchedule.current) return TaskSchedule(model)
    val editing = LocalEditing.current
    val active = editing.task === model
    if (active) {
        LaunchedEffect(model.phase) {
            if (model.phase == EditPhase.Saved) editing.finish()
        }
        if (editing.pending != null && model.phase != EditPhase.Saving && model.phase != EditPhase.Saved) {
            DiscardChanges(editing::keepEditing, editing::finish)
        }
        if (editing.inline) {
            val saving = model.phase == EditPhase.Saving
            TitleField(model)
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                TextButton(onClick = { editing.leave() }, enabled = !saving) { Text("Cancel") }
                Button(onClick = { model.save(false) }, enabled = model.canSave) {
                    Text(if (saving) "Saving…" else "Save title")
                }
            }
            return
        }
        TaskEditor(model, editing)
    }
    Text(model.title, style = MaterialTheme.typography.headlineSmall)
    Text("Duration: ${model.duration.toMinutes()} min")
    Button(onClick = model::toggleFavorite) {
        Text(if (model.isFavorite) "Remove from Favorites" else "Add to Favorites")
    }
    FilledTonalButton(onClick = { editing.begin(model, inPlace = false) }) { Text("Edit task") }
    OutlinedButton(onClick = { editing.begin(model, inPlace = true) }) { Text("Rename in place") }
    OutlinedButton(onClick = model::toggleCompleted) {
        Text(if (model.completed) "Reopen task" else "Mark complete")
    }
}

@Composable
private fun TitleField(model: TaskDetailViewModel) {
    val title = rememberOahuTextFieldState(model::draftTitle)
    OutlinedTextField(
        state = title.state, inputTransformation = title.inputTransformation,
        enabled = model.phase != EditPhase.Saving, modifier = Modifier.fillMaxWidth(),
        lineLimits = TextFieldLineLimits.SingleLine, keyboardOptions = KeyboardOptions(autoCorrectEnabled = false),
        label = { Text("Title") },
    )
}

@Composable
private fun DiscardChanges(keep: () -> Unit, discard: () -> Unit) {
    AlertDialog(
        onDismissRequest = keep, title = { Text("Discard changes?") },
        dismissButton = { TextButton(onClick = keep) { Text("Keep editing") } },
        confirmButton = {
            TextButton(onClick = discard) { Text("Discard", color = MaterialTheme.colorScheme.error) }
        },
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun TaskEditor(model: TaskDetailViewModel, editing: TaskEditing) {
    var failNext by remember { mutableStateOf(false) }
    val saving = model.phase == EditPhase.Saving
    val failed = model.phase == EditPhase.Failed
    fun canDismiss(): Boolean {
        if (model.phase == EditPhase.Saving) return false
        if (!model.hasChanges) return true
        editing.leave()
        return false
    }
    fun requestClose() {
        if (model.phase != EditPhase.Saving) editing.leave()
    }

    // Veto hiding before Material animates the sheet away. Both visible heights remain available.
    val sheet = rememberModalBottomSheetState(
        confirmValueChange = { target -> target != SheetValue.Hidden || canDismiss() },
    )
    ModalBottomSheet(sheetState = sheet, onDismissRequest = ::requestClose) {
        Column(
            Modifier.fillMaxWidth().heightIn(min = LocalConfiguration.current.screenHeightDp.dp * 0.6f)
                .imePadding().padding(horizontal = 20.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("Edit task", Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
                TextButton(onClick = ::requestClose, enabled = !saving) { Text("Cancel") }
                if (saving) {
                    CircularProgressIndicator(Modifier.size(32.dp).semantics { contentDescription = "Saving" })
                } else {
                    Button(enabled = model.canSave, onClick = {
                        model.save(failNext)
                        failNext = false
                    }) { Text(if (failed) "Retry" else "Save") }
                }
            }
            Column(
                Modifier.verticalScroll(rememberScrollState()).padding(vertical = 16.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                if (failed) {
                    Text(
                        "Save failed. Your draft is here.",
                        Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                        color = MaterialTheme.colorScheme.error,
                    )
                    Text("Saved: ${model.title} · ${model.duration.toMinutes()} min")
                }
                TitleField(model)
                MinuteStepper(model.draftMinutes, enabled = !saving) { model.draftMinutes = it }
                HorizontalDivider()
                Text("Example controls", style = MaterialTheme.typography.titleSmall)
                Row(
                    Modifier.fillMaxWidth().toggleable(failNext, enabled = !saving, role = Role.Switch) { failNext = it },
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text("Fail next save", Modifier.weight(1f))
                    Switch(checked = failNext, enabled = !saving, onCheckedChange = null)
                }
            }
        }
    }
}

@Composable
internal fun MinuteStepper(minutes: Int, enabled: Boolean = true, change: (Int) -> Unit) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text("Minutes: ${minutes}", Modifier.weight(1f))
        IconButton(
            enabled = enabled && minutes > 15, onClick = { change(minutes - 15) },
            modifier = Modifier.semantics { contentDescription = "Decrease minutes" },
        ) { Text("−", style = MaterialTheme.typography.headlineSmall) }
        IconButton(enabled = enabled && minutes < 480, onClick = { change(minutes + 15) }) {
            Icon(Icons.Default.Add, contentDescription = "Increase minutes")
        }
    }
}
