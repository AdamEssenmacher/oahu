package com.adamessenmacher.referenceapp

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.List
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Star
import androidx.compose.material3.*
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.OahuMount

private data class Destination(val title: String, val mountId: Long)

private enum class Tab(val icon: ImageVector) {
    Explore(Icons.Default.Home), Projects(Icons.AutoMirrored.Filled.List), Favorites(Icons.Default.Star)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun GalleryViewModelScreen(model: GalleryViewModel) {
    // Mount IDs belong to this gallery. Never restore an ID into a new activity.
    var tab by remember(model) { mutableStateOf(Tab.Explore) }
    val pages = remember(model) { mutableStateMapOf<Tab, Destination>() }
    val scrolls = remember(model) { Tab.entries.associateWith { ScrollState(0) } }
    val visits = rememberSaveableStateHolder()
    val page = pages[tab]
    fun up() {
        visits.removeState(tab.name)
        pages.remove(tab)
    }
    BackHandler(enabled = page != null || tab != Tab.Explore) {
        if (page != null) up() else tab = Tab.Explore
    }
    val colors = if (isSystemInDarkTheme()) darkColorScheme(primary = Color(0xFF83D5CB))
                 else lightColorScheme(primary = Color(0xFF006B61), surface = Color(0xFFF5F8F7))
    MaterialTheme(colorScheme = colors) {
        Surface(Modifier.fillMaxSize()) {
            Column(Modifier.safeDrawingPadding()) {
                TopAppBar(
                    title = { Text(page?.title ?: tab.name) },
                    navigationIcon = {
                        if (page != null) {
                            IconButton(onClick = { up() }) {
                                Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Navigate up")
                            }
                        }
                    },
                    windowInsets = WindowInsets(0),
                )
                Box(Modifier.weight(1f).fillMaxWidth()) {
                    if (page == null) {
                        Gallery(model, tab, scrolls.getValue(tab)) { pages[tab] = it }
                    } else {
                        visits.SaveableStateProvider(tab.name) {
                            if (page.mountId == model.inboxId) {
                                // The inbox owns the scroll container for pull-to-refresh.
                                OahuMount(page.mountId)
                            } else {
                                Column(
                                    Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 24.dp, vertical = 12.dp),
                                    verticalArrangement = Arrangement.spacedBy(16.dp),
                                ) {
                                    OahuMount(page.mountId)
                                    if (page.mountId == model.digestId) DigestDemoActions(model)
                                }
                            }
                        }
                    }
                }
                if (page == null || tab != Tab.Explore) {
                    NavigationBar(windowInsets = WindowInsets(0)) {
                        Tab.entries.forEach { item ->
                            NavigationBarItem(
                                selected = tab == item,
                                onClick = { tab = item },
                                icon = { Icon(item.icon, contentDescription = null) },
                                label = { Text(item.name) },
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Gallery(model: GalleryViewModel, tab: Tab, scroll: ScrollState, open: (Destination) -> Unit) {
    Column(
        Modifier.verticalScroll(scroll).padding(20.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        if (tab == Tab.Explore) {
            Section("First steps")
            Example("Counter", model.counterId, open)
            Example("View cancellation", model.loadsId, open)
            Section("Input")
            Example("Text editing", model.editingId, open)
            Example("Password form", model.passwordFormId, open)
            Example("Dependent controls", model.controlsId, open)
            Section("Settings")
            Example("Digest settings", model.digestId, open)
        } else {
            val tasks = if (model.selection == Workspace.Studio) model.studioTasks else model.homeTasks
            Section(model.project)
            if (tab == Tab.Projects) Example("Task inbox", model.inboxId, open)
            if (tab == Tab.Favorites && tasks.none { it.isFavorite }) Text("No favorites")
            for (task in tasks) {
                if (tab == Tab.Projects || task.isFavorite) {
                    Example(task.title, task.mountId, open, task.isFavorite)
                }
            }
        }
    }
}

@Composable
private fun Section(title: String) {
    Text(title, Modifier.padding(top = 8.dp), style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary)
}

@Composable
private fun Example(title: String, id: Long, open: (Destination) -> Unit, favorite: Boolean = false) {
    Surface(
        onClick = { open(Destination(title, id)) },
        shape = MaterialTheme.shapes.large,
        tonalElevation = 2.dp,
    ) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 14.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Text(if (favorite) "★  $title" else title, Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
        }
    }
}
