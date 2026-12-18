package com.adamessenmacher.referenceapp

import android.content.Intent
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.OahuMount

internal val GalleryViewModel.tasks: List<TaskRow>
    get() = if (selection == Workspace.Studio) studioTasks else homeTasks

@Composable
private fun shareTask(task: TaskRow): () -> Unit {
    val context = LocalContext.current
    return {
        val send = Intent(Intent.ACTION_SEND).apply {
            type = "text/plain"
            putExtra(Intent.EXTRA_TEXT, "oahu-reference://task/${task.key}")
        }
        context.startActivity(Intent.createChooser(send, "Share task link"))
    }
}

@Composable
internal fun TaskDestination(
    model: GalleryViewModel, taskKey: String, schedule: Boolean, linked: Boolean, openSchedule: () -> Unit,
) {
    // A favorite can disappear from the grid without leaving the board.
    val task = model.tasks.firstOrNull { it.key == taskKey }
    if (task == null) {
        Text(if (linked) "Task unavailable" else "Task deleted", style = MaterialTheme.typography.headlineSmall)
        return
    }
    CompositionLocalProvider(LocalSchedule provides schedule) {
        key(task.mountId) { OahuMount(task.mountId) }
    }
    if (!schedule && !LocalEditing.current.inline) {
        OutlinedButton(onClick = openSchedule) { Text("Schedule") }
        OutlinedButton(onClick = shareTask(task)) { Text("Share task link") }
    }
}

@Composable
internal fun TaskCard(model: GalleryViewModel, task: TaskRow, open: (TaskRow) -> Unit, tile: Boolean = false) {
    var expanded by remember { mutableStateOf(false) }
    val share = shareTask(task)
    Surface(
        modifier = Modifier.combinedClickable(
            onClick = { open(task) }, onLongClick = { expanded = true }, onLongClickLabel = "Task actions",
        ),
        shape = MaterialTheme.shapes.large,
        tonalElevation = 2.dp,
    ) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = if (tile) 104.dp else 64.dp).padding(start = 16.dp, end = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                task.label,
                Modifier.weight(1f).padding(vertical = 12.dp).semantics {
                    if (task.completed) stateDescription = "Completed"
                },
                style = MaterialTheme.typography.titleMedium,
                textDecoration = if (task.completed) TextDecoration.LineThrough else null,
            )
            Box {
                IconButton(onClick = { expanded = true }) {
                    Icon(Icons.Default.MoreVert, contentDescription = "Actions for ${task.title}")
                }
                DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                    DropdownMenuItem(
                        text = { Text(if (task.isFavorite) "Remove from Favorites" else "Add to Favorites") },
                        onClick = { expanded = false; model.toggleTaskFavorite(task.key) },
                    )
                    DropdownMenuItem(text = { Text("Share task link") }, onClick = { expanded = false; share() })
                    DropdownMenuItem(
                        text = { Text("Delete", color = MaterialTheme.colorScheme.error) },
                        onClick = { expanded = false; model.deleteTasks(listOf(task.key)) },
                    )
                }
            }
        }
    }
}

internal val TaskRow.label: String get() = if (isFavorite) "★  $title" else title

@Composable
internal fun UndoDeletion(model: GalleryViewModel) {
    if (model.canUndoDelete) {
        OutlinedButton(onClick = model::undoDelete, modifier = Modifier.fillMaxWidth().padding(12.dp)) {
            Text("Undo Delete")
        }
    }
}
