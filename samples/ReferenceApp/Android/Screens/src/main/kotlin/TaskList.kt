package com.adamessenmacher.referenceapp

import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import kotlin.math.abs

@Composable
internal fun TaskList(model: GalleryViewModel, drafts: MutableMap<Workspace, String>, open: (TaskRow) -> Unit) {
    var query by rememberSaveable { mutableStateOf("") }
    var favoritesOnly by rememberSaveable { mutableStateOf(false) }
    var editing by rememberSaveable { mutableStateOf(false) }
    var marked by rememberSaveable { mutableStateOf(listOf<String>()) }
    var creating by remember { mutableStateOf(false) }
    var filtering by remember { mutableStateOf(false) }
    val filtered = favoritesOnly || query.isNotEmpty()
    val tasks = if (!filtered) model.tasks else model.tasks.filter {
        (!favoritesOnly || it.isFavorite) && it.title.contains(query, ignoreCase = true)
    }
    val list = rememberLazyListState()
    fun search(value: String) {
        query = value
        marked = emptyList()
        list.requestScrollToItem(0)
    }
    Column(Modifier.fillMaxSize().padding(horizontal = 16.dp)) {
        OutlinedTextField(
            value = query, onValueChange = ::search, singleLine = true,
            modifier = Modifier.fillMaxWidth(), label = { Text("Search tasks") },
            trailingIcon = {
                if (query.isNotEmpty()) IconButton(onClick = { search("") }) {
                    Icon(Icons.Default.Close, contentDescription = "Clear search")
                }
            },
        )
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            if (editing) {
                val selected = tasks.mapNotNull { it.key.takeIf(marked::contains) }
                TextButton(
                    enabled = selected.isNotEmpty(),
                    onClick = {
                        model.deleteTasks(selected)
                        marked = emptyList()
                        editing = false
                    },
                ) { Text("Delete selected") }
            } else {
                TextButton(onClick = { filtering = true }) { Text(if (favoritesOnly) "Filters (1)" else "Filters") }
                Button(onClick = { creating = true }) { Text("New task") }
            }
            TextButton(onClick = { editing = !editing; marked = emptyList() }) {
                Text(if (editing) "Done" else "Edit")
            }
        }
        if (tasks.isEmpty()) Text("No matching tasks", Modifier.padding(vertical = 16.dp))
        LazyColumn(
            state = list, modifier = Modifier.weight(1f),
            contentPadding = PaddingValues(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            items(tasks, key = { it.key }) { task ->
                if (editing) {
                    EditRow(task, task.key in marked, if (filtered) null else list, model) { selected ->
                        marked = if (selected) marked + task.key else marked - task.key
                    }
                } else {
                    // Undo restores the domain key with a new mount and a fresh swipe state.
                    key(task.mountId) { SwipeRow(model, task, open) }
                }
            }
        }
        if (!editing) UndoDeletion(model)
    }
    if (creating) NewTask(model, drafts) { creating = false }
    if (filtering) TaskFilters(favoritesOnly, dismiss = { filtering = false }) {
        favoritesOnly = it
        search(query)
    }
}

@Composable
private fun SwipeRow(model: GalleryViewModel, task: TaskRow, open: (TaskRow) -> Unit) {
    SwipeToDismissBox(
        state = rememberSwipeToDismissBoxState(),
        enableDismissFromStartToEnd = false,
        onDismiss = { model.deleteTasks(listOf(task.key)) },
        backgroundContent = {
            Box(
                Modifier.fillMaxSize().background(MaterialTheme.colorScheme.errorContainer, MaterialTheme.shapes.large)
                    .padding(horizontal = 16.dp),
                contentAlignment = Alignment.CenterEnd,
            ) { Text("Delete", color = MaterialTheme.colorScheme.onErrorContainer) }
        },
    ) { TaskCard(model, task, open) }
}

@Composable
private fun EditRow(
    task: TaskRow, selected: Boolean, list: LazyListState?, model: GalleryViewModel, select: (Boolean) -> Unit,
) {
    var offset by remember { mutableFloatStateOf(0f) }
    var showMoves by remember { mutableStateOf(false) }
    Surface(
        Modifier.zIndex(if (offset == 0f) 0f else 1f).graphicsLayer { translationY = offset },
        shape = MaterialTheme.shapes.large,
        color = if (selected) MaterialTheme.colorScheme.secondaryContainer else MaterialTheme.colorScheme.surfaceContainer,
    ) {
        Row(Modifier.fillMaxWidth().heightIn(min = 64.dp), verticalAlignment = Alignment.CenterVertically) {
            Row(
                Modifier.weight(1f).toggleable(selected, role = Role.Checkbox, onValueChange = select).padding(12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Checkbox(checked = selected, onCheckedChange = null)
                Text(task.label, Modifier.padding(start = 12.dp))
            }
            if (list != null) {
                Box {
                    IconButton(
                        onClick = { showMoves = true },
                        modifier = Modifier.pointerInput(task.key, list) {
                            detectDragGestures(
                                onDragCancel = { offset = 0f },
                                onDragEnd = {
                                    // Only the unfiltered list has the same indices as the board.
                                    val visible = list.layoutInfo.visibleItemsInfo
                                    val row = visible.firstOrNull { it.key == task.key }
                                    if (row != null) {
                                        val center = row.offset + row.size / 2 + offset
                                        val target = visible.minBy { abs(it.offset + it.size / 2 - center) }
                                        if (row.index != target.index) model.moveTask(TaskMove(task.key, target.index))
                                    }
                                    offset = 0f
                                },
                            ) { change, delta ->
                                change.consume()
                                offset += delta.y
                            }
                        },
                    ) { Icon(Icons.Default.Menu, contentDescription = "Move ${task.title}") }
                    DropdownMenu(expanded = showMoves, onDismissRequest = { showMoves = false }) {
                        val index = model.tasks.indexOfFirst { it.key == task.key }
                        for (step in listOf(-1, 1)) {
                            DropdownMenuItem(
                                text = { Text(if (step < 0) "Move up" else "Move down") },
                                enabled = index + step in model.tasks.indices,
                                onClick = {
                                    showMoves = false
                                    model.moveTask(TaskMove(task.key, index + step))
                                },
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
internal fun FavoritesGrid(model: GalleryViewModel, open: (TaskRow) -> Unit) {
    val favorites = model.tasks.filter { it.isFavorite }
    Column(Modifier.fillMaxSize().padding(horizontal = 16.dp)) {
        if (favorites.isEmpty()) {
            Text("No favorites", style = MaterialTheme.typography.titleMedium)
            Text("Open a project task and add it to Favorites.")
        } else {
            Text(if (favorites.size == 1) "1 favorite" else "${favorites.size} favorites")
        }
        LazyVerticalGrid(
            columns = GridCells.Adaptive(150.dp), modifier = Modifier.weight(1f),
            contentPadding = PaddingValues(vertical = 12.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            items(favorites, key = { it.key }) { task -> TaskCard(model, task, open, tile = true) }
        }
        UndoDeletion(model)
    }
}
