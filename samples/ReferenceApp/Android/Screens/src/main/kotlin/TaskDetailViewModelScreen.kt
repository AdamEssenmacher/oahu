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

// Up, system Back, tab changes and the wide workspace sidebar all leave the same visit.
internal class InlineRename {
    var task by mutableStateOf<TaskDetailViewModel?>(null)
        private set
    var pending by mutableStateOf<(() -> Unit)?>(null)
        private set

    fun begin(model: TaskDetailViewModel) {
        model.beginEdit()
        task = model
    }

    fun leave(action: () -> Unit = {}) {
        val model = task
        when {
            model == null -> action()
            model.phase == EditPhase.Saving || model.hasChanges -> pending = action
            else -> {
                finish()
                action()
            }
        }
    }

    fun keepEditing() { pending = null }

    fun finish() {
        val next = pending
        pending = null
        task?.let { if (it.phase != EditPhase.Saved) it.discard() }
        task = null
        next?.invoke()
    }
}

internal val LocalRename = staticCompositionLocalOf<InlineRename> { error("Missing gallery navigation") }

@Composable
fun TaskDetailViewModelScreen(model: TaskDetailViewModel) {
    if (LocalSchedule.current) return TaskSchedule(model)
    val rename = LocalRename.current
    var sheet by remember(model) { mutableStateOf(false) }
    if (rename.task === model) {
        val saving = model.phase == EditPhase.Saving
        LaunchedEffect(model.phase) {
            if (model.phase == EditPhase.Saved) rename.finish()
        }
        TitleField(model)
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            TextButton(onClick = { rename.leave() }, enabled = !saving) { Text("Cancel") }
            Button(onClick = { model.save(false) }, enabled = model.canSave) {
                Text(if (saving) "Saving…" else "Save title")
            }
        }
        if (rename.pending != null && !saving && model.phase != EditPhase.Saved) {
            DiscardChanges(rename::keepEditing, rename::finish)
        }
        return
    }
    Text(model.title, style = MaterialTheme.typography.headlineSmall)
    Text("Duration: ${model.duration.toMinutes()} min")
    Button(onClick = model::toggleFavorite) {
        Text(if (model.isFavorite) "Remove from Favorites" else "Add to Favorites")
    }
    FilledTonalButton(onClick = { model.beginEdit(); sheet = true }) { Text("Edit task") }
    OutlinedButton(onClick = { rename.begin(model) }) { Text("Rename in place") }
    if (sheet) TaskEditor(model) { sheet = false }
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
private fun TaskEditor(model: TaskDetailViewModel, close: () -> Unit) {
    var confirming by remember { mutableStateOf(false) }
    var failNext by remember { mutableStateOf(false) }
    val saving = model.phase == EditPhase.Saving
    val failed = model.phase == EditPhase.Failed
    fun discard() {
        model.discard()
        close()
    }
    fun canDismiss(): Boolean {
        if (model.phase == EditPhase.Saving) return false
        if (!model.hasChanges) return true
        confirming = true
        return false
    }
    fun requestClose() {
        if (canDismiss()) discard()
    }

    // Veto hiding before Material animates the sheet away. Both visible heights remain available.
    val sheet = rememberModalBottomSheetState(
        confirmValueChange = { target -> target != SheetValue.Hidden || canDismiss() },
    )
    LaunchedEffect(model.phase) {
        if (model.phase == EditPhase.Saved) close()
    }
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
    if (confirming) DiscardChanges({ confirming = false }, ::discard)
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
