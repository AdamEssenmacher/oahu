package com.adamessenmacher.referenceapp

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.List
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.Star
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.OahuMount

private sealed class Page(val title: String) {
    object Drawer : Page("Workspace drawer")
    object Inbox : Page("Task inbox")
    class Tasks(project: String) : Page(project)
    class Task(val key: String, val schedule: Boolean = false) : Page(if (schedule) "Schedule" else "Task")
    class Screen(title: String, val mountId: Long) : Page(title)
}

private enum class Tab(val icon: ImageVector) {
    Explore(Icons.Default.Home), Projects(Icons.AutoMirrored.Filled.List), Favorites(Icons.Default.Star)
}

@Composable
fun GalleryViewModelScreen(model: GalleryViewModel) {
    // Mount IDs belong to this gallery. Never restore an ID into a new activity.
    var tab by remember(model) { mutableStateOf(Tab.Explore) }
    val stacks = remember(model) { Tab.entries.associateWith { mutableStateListOf<Page>() } }
    val drafts = remember(model) { mutableStateMapOf<Workspace, String>() }
    val rename = remember(model) { InlineRename() }
    val visits = rememberSaveableStateHolder()
    val stack = stacks.getValue(tab)
    val page = stack.lastOrNull()
    fun pop() {
        visits.removeState("${tab.name}:${stack.size}")
        stack.removeAt(stack.lastIndex)
    }
    fun select(workspace: Workspace) {
        if (model.selection == workspace) return
        model.selection = workspace
        // Keep Explore, including the drawer example, independent of either board.
        for (owner in listOf(Tab.Projects, Tab.Favorites)) {
            val history = stacks.getValue(owner)
            for (depth in 0..history.size) visits.removeState("${owner.name}:$depth")
            history.clear()
        }
    }
    BackHandler(enabled = page != null || tab != Tab.Explore) {
        rename.leave { if (page != null) pop() else tab = Tab.Explore }
    }
    val colors = if (isSystemInDarkTheme()) darkColorScheme(primary = Color(0xFF83D5CB))
                 else lightColorScheme(primary = Color(0xFF006B61), surface = Color(0xFFF5F8F7))
    MaterialTheme(colorScheme = colors) {
        CompositionLocalProvider(LocalRename provides rename) {
            Surface(Modifier.fillMaxSize()) {
                BoxWithConstraints(Modifier.safeDrawingPadding()) {
                    val wide = maxWidth >= 840.dp
                    val body: @Composable (() -> Unit) -> Unit = { show ->
                        GalleryLayout(
                            model, tab, page, wide,
                            switchTab = { target -> if (tab != target) rename.leave { tab = target } },
                            up = { rename.leave(::pop) },
                            select = { target -> if (model.selection != target) rename.leave { select(target) } },
                        ) {
                            visits.SaveableStateProvider("${tab.name}:${stack.size}") {
                                val openTask: (TaskRow) -> Unit = { stack.add(Page.Task(it.key)) }
                                when (page) {
                                    Page.Drawer -> DrawerExample(model.selection, show)
                                    Page.Inbox -> OahuMount(model.inboxId)
                                    is Page.Tasks -> TaskList(model, drafts, openTask)
                                    is Page.Task -> Form {
                                        TaskDestination(model, page.key, page.schedule) {
                                            stack.add(Page.Task(page.key, schedule = true))
                                        }
                                    }
                                    is Page.Screen -> Form {
                                        OahuMount(page.mountId)
                                        if (page.mountId == model.digestId) DigestDemoActions(model)
                                    }
                                    null -> if (tab == Tab.Favorites) {
                                        FavoritesGrid(model, openTask)
                                    } else {
                                        Form { Gallery(model, tab) { stack.add(it) } }
                                    }
                                }
                            }
                        }
                    }
                    if (page == Page.Drawer) WorkspaceDrawer(model.selection, ::select, maxWidth, body)
                    else body {}
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun GalleryLayout(
    model: GalleryViewModel, tab: Tab, page: Page?, wide: Boolean,
    switchTab: (Tab) -> Unit, up: () -> Unit, select: (Workspace) -> Unit,
    content: @Composable () -> Unit,
) {
    var sidebar by remember { mutableStateOf(true) }
    val projects = tab == Tab.Projects
    val navigation = tab != Tab.Explore || page == null || page == Page.Drawer
    Row(Modifier.fillMaxSize()) {
        if (wide && navigation) {
            NavigationRail(windowInsets = WindowInsets(0)) {
                Tab.entries.forEach { item ->
                    NavigationRailItem(
                        selected = tab == item, onClick = { switchTab(item) },
                        icon = { Icon(item.icon, contentDescription = null) },
                        label = { Text(item.name) },
                    )
                }
            }
        }
        if (projects && wide && sidebar) {
            PermanentDrawerSheet(Modifier.width(248.dp), windowInsets = WindowInsets(0)) {
                WorkspaceList(model.selection, select)
            }
        }
        Column(Modifier.weight(1f)) {
            TopAppBar(
                title = { Text(if (LocalRename.current.task != null) "Rename task" else page?.title ?: tab.name, maxLines = 1) },
                navigationIcon = {
                    if (page != null) {
                        IconButton(onClick = up) {
                            Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Navigate up")
                        }
                    }
                },
                actions = {
                    if (projects && wide) {
                        IconButton(onClick = { sidebar = !sidebar }) {
                            Icon(Icons.Default.Menu, if (sidebar) "Hide sidebar" else "Show sidebar")
                        }
                    } else if (projects && page == null) {
                        WorkspaceMenu(model.selection, select)
                    }
                },
                windowInsets = WindowInsets(0),
            )
            Box(Modifier.weight(1f).fillMaxWidth()) { content() }
            if (navigation && !wide) {
                NavigationBar(windowInsets = WindowInsets(0)) {
                    Tab.entries.forEach { item ->
                        NavigationBarItem(
                            selected = tab == item, onClick = { switchTab(item) },
                            icon = { Icon(item.icon, contentDescription = null) },
                            label = { Text(item.name) },
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun Form(content: @Composable ColumnScope.() -> Unit) {
    Column(
        Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
        content = content,
    )
}

@Composable
private fun Gallery(model: GalleryViewModel, tab: Tab, open: (Page) -> Unit) {
    if (tab == Tab.Explore) {
        @Composable
        fun Sample(title: String, id: Long) {
            Example(title) { open(Page.Screen(title, id)) }
        }
        Section("First steps")
        Sample("Counter", model.counterId)
        Sample("View cancellation", model.loadsId)
        Section("Input")
        Sample("Text editing", model.editingId)
        Sample("Password form", model.passwordFormId)
        Sample("Dependent controls", model.controlsId)
        Section("Settings")
        Sample("Digest settings", model.digestId)
        Example(Page.Drawer.title) { open(Page.Drawer) }
    } else {
        Example(Page.Inbox.title) { open(Page.Inbox) }
        Example(model.project) { open(Page.Tasks(model.project)) }
    }
}

@Composable
private fun Section(title: String) {
    Text(title, Modifier.padding(top = 8.dp), style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary)
}

@Composable
private fun Example(title: String, open: () -> Unit) {
    Surface(onClick = open, shape = MaterialTheme.shapes.large, tonalElevation = 2.dp) {
        Text(title, Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 14.dp),
            style = MaterialTheme.typography.titleMedium)
    }
}
