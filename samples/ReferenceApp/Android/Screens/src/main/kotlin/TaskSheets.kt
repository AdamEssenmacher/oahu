package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun TaskSheet(title: String, dismiss: () -> Unit, content: @Composable ColumnScope.() -> Unit) {
    ModalBottomSheet(
        onDismissRequest = dismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
    ) {
        Column(
            Modifier.fillMaxWidth().imePadding().verticalScroll(rememberScrollState()).padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Text(title, style = MaterialTheme.typography.headlineSmall)
            content()
        }
    }
}

@Composable
internal fun NewTask(
    model: GalleryViewModel,
    drafts: MutableMap<Workspace, String>,
    dismiss: () -> Unit,
) {
    val workspace = remember { model.selection }
    val title = drafts[workspace].orEmpty()
    var confirming by remember { mutableStateOf(false) }
    fun clear() {
        drafts.remove(workspace)
        dismiss()
    }

    // Dismissing the sheet keeps the draft. Only Add or an explicit discard consumes it.
    TaskSheet("New task", dismiss) {
        OutlinedTextField(
            value = title, onValueChange = { drafts[workspace] = it },
            modifier = Modifier.fillMaxWidth(), singleLine = true, label = { Text("Task title") },
        )
        Text("Swipe down to keep a draft in this workspace.", style = MaterialTheme.typography.bodyMedium)
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.End)) {
            TextButton(onClick = { if (title.isBlank()) clear() else confirming = true }) { Text("Cancel") }
            Button(
                enabled = title.isNotBlank() && model.selection == workspace,
                onClick = {
                    model.addTask(title)
                    clear()
                },
            ) { Text("Add") }
        }
    }
    if (confirming) {
        AlertDialog(
            onDismissRequest = { confirming = false },
            title = { Text("Discard new task?") },
            dismissButton = { TextButton(onClick = { confirming = false }) { Text("Keep editing") } },
            confirmButton = {
                TextButton(onClick = ::clear) { Text("Discard", color = MaterialTheme.colorScheme.error) }
            },
        )
    }
}

@Composable
internal fun TaskFilters(initial: Boolean, dismiss: () -> Unit, apply: (Boolean) -> Unit) {
    var favorites by remember { mutableStateOf(initial) }
    TaskSheet("Filters", dismiss) {
        Row(
            Modifier.fillMaxWidth().toggleable(favorites, role = Role.Switch) { favorites = it },
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text("Favorites only", Modifier.weight(1f))
            Switch(checked = favorites, onCheckedChange = null)
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.End)) {
            TextButton(onClick = dismiss) { Text("Cancel") }
            Button(onClick = { apply(favorites); dismiss() }) { Text("Done") }
        }
    }
}
