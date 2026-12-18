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
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.OahuMount

private sealed class Page(val title: String) {
    object Drawer : Page("Workspace drawer")
    object Agenda : Page("Agenda")
    object Inbox : Page("Task inbox")
    class Tasks(project: String) : Page(project)
    class Task(val key: String, val schedule: Boolean = false, val request: Long? = null)
        : Page(if (schedule) "Schedule" else "Task")
    class Screen(title: String, val mountId: Long) : Page(title)
}

private enum class Tab(val icon: ImageVector) {
    Explore(Icons.Default.Home), Projects(Icons.AutoMirrored.Filled.List), Favorites(Icons.Default.Star)
}

@Composable
fun GalleryViewModelScreen(model: GalleryViewModel) {
    LaunchedEffect(model) { model.awaitLoadPlanner() }
    when (model.storage) {
        StoragePhase.Loading -> Box(Modifier.fillMaxSize(), contentAlignment = androidx.compose.ui.Alignment.Center) {
            CircularProgressIndicator()
        }
        StoragePhase.ReadFailed, StoragePhase.InvalidPlanner -> PlannerOpenError(model)
        else -> Column(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1f)) { Tabs(model) }
            if (model.storage == StoragePhase.Conflict) {
                Text(
                    "Another window changed the planner. These edits aren’t saved. Reopen the app to load the latest tasks.",
                    Modifier.navigationBarsPadding().padding(16.dp),
                )
            } else if (model.storage == StoragePhase.WriteFailed) {
                Button(onClick = { model.retryWrite() }, modifier = Modifier.navigationBarsPadding()) {
                    Text("Changes unsaved. Retry")
                }
            }
        }
    }
}

@Composable
private fun PlannerOpenError(model: GalleryViewModel) {
    var confirming by remember(model) { mutableStateOf(false) }
    val invalid = model.storage == StoragePhase.InvalidPlanner
    Column(
        Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState()).padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp, androidx.compose.ui.Alignment.CenterVertically),
        horizontalAlignment = androidx.compose.ui.Alignment.CenterHorizontally,
    ) {
        Text("Couldn’t open planner", Modifier.semantics { heading() }, style = MaterialTheme.typography.titleLarge)
        Text(if (invalid) "The saved file is damaged or uses an unsupported format."
            else "Check that the planner file is accessible and try again.")
        Button(onClick = { model.loadPlanner() }) { Text("Try again") }
        if (invalid) {
            TextButton(onClick = { confirming = true }) { Text("Use example tasks") }
        }
    }
    if (invalid && confirming) {
        AlertDialog(
            onDismissRequest = { confirming = false },
            title = { Text("Start with example tasks?") },
            text = {
                Text("The app will keep a backup of the original file on this device and replace both workspaces with example tasks.")
            },
            dismissButton = { TextButton(onClick = { confirming = false }) { Text("Cancel") } },
            confirmButton = {
                TextButton(onClick = {
                    confirming = false
                    model.recoverPlanner()
                }) { Text("Start over") }
            },
        )
    }
}

@Composable
private fun Tabs(model: GalleryViewModel) {
    // Mount IDs belong to this gallery. Never restore an ID into a new activity.
    var tab by remember(model) { mutableStateOf(Tab.Explore) }
    val stacks = remember(model) { Tab.entries.associateWith { mutableStateListOf<Page>() } }
    val drafts = remember(model) { mutableStateMapOf<Workspace, String>() }
    val editing = remember(model) { TaskEditing() }
    val visits = rememberSaveableStateHolder()
    val stack = stacks.getValue(tab)
    val page = stack.lastOrNull()
    fun visitKey(owner: Tab, depth: Int): String {
        val task = stacks.getValue(owner).getOrNull(depth - 1) as? Page.Task
        return "${owner.name}:$depth:${task?.request}"
    }
    fun pop() {
        visits.removeState(visitKey(tab, stack.size))
        stack.removeAt(stack.lastIndex)
    }
    fun clear(owner: Tab) {
        val history = stacks.getValue(owner)
        for (depth in 0..history.size) visits.removeState(visitKey(owner, depth))
        history.clear()
    }
    fun select(workspace: Workspace) {
        if (model.selection == workspace) return
        model.selection = workspace
        clear(Tab.Projects)
        clear(Tab.Favorites)
    }
    // Save only domain keys. A new activity owns a new gallery and fresh registrations.
    var workspace by rememberSaveable { mutableStateOf(model.selection.name) }
    var activeTab by rememberSaveable { mutableStateOf(Tab.Explore.name) }
    var projectTask by rememberSaveable { mutableStateOf<String?>(null) }
    var projectSchedule by rememberSaveable { mutableStateOf(false) }
    var favoriteTask by rememberSaveable { mutableStateOf<String?>(null) }
    var favoriteSchedule by rememberSaveable { mutableStateOf(false) }
    val link = model.pendingLink
    var restored by remember(model) { mutableStateOf(false) }
    LaunchedEffect(model) {
        if (model.pendingLink == null) {
            select(Workspace.valueOf(workspace))
            tab = Tab.valueOf(activeTab)
            fun restoreTask(owner: Tab, key: String?, schedule: Boolean) {
                if (key == null) return
                stacks.getValue(owner).apply {
                    if (owner == Tab.Projects) add(Page.Tasks(model.project))
                    add(Page.Task(key, request = 0L))
                    if (schedule) add(Page.Task(key, schedule = true))
                }
            }
            restoreTask(Tab.Projects, projectTask, projectSchedule)
            restoreTask(Tab.Favorites, favoriteTask, favoriteSchedule)
        }
        restored = true
    }
    // Do not overwrite restored keys with the empty stack of the initial composition.
    SideEffect {
        if (restored) {
            workspace = model.selection.name
            activeTab = tab.name
            val project = stacks.getValue(Tab.Projects).lastOrNull() as? Page.Task
            val favorite = stacks.getValue(Tab.Favorites).lastOrNull() as? Page.Task
            projectTask = project?.key
            projectSchedule = project?.schedule == true
            favoriteTask = favorite?.key
            favoriteSchedule = favorite?.schedule == true
        }
    }
    LaunchedEffect(link?.request) {
        if (link == null) return@LaunchedEffect
        editing.leave {
            if (model.selection == link.workspace) clear(Tab.Projects) else select(link.workspace)
            tab = Tab.Projects
            // A link is a fresh visit, even when it replaces the same task at the same depth.
            stacks.getValue(Tab.Projects).apply {
                add(Page.Tasks(model.project))
                add(Page.Task(link.key, request = link.request))
            }
        }
        // The native guard now owns the request, including any deferred action.
        model.consumeLink(link.request)
    }
    BackHandler(enabled = page != null || tab != Tab.Explore) {
        editing.leave { if (page != null) pop() else tab = Tab.Explore }
    }
    val colors = if (isSystemInDarkTheme()) darkColorScheme(primary = Color(0xFF83D5CB))
                 else lightColorScheme(primary = Color(0xFF006B61), surface = Color(0xFFF5F8F7))
    MaterialTheme(colorScheme = colors) {
        CompositionLocalProvider(LocalEditing provides editing) {
            Surface(Modifier.fillMaxSize()) {
                BoxWithConstraints(Modifier.safeDrawingPadding()) {
                    val wide = maxWidth >= 840.dp
                    val body: @Composable (() -> Unit) -> Unit = { show ->
                        GalleryLayout(
                            model, tab, page, wide,
                            switchTab = { target -> if (tab != target) editing.leave { tab = target } },
                            up = { editing.leave(::pop) },
                            select = { target -> if (model.selection != target) editing.leave { select(target) } },
                        ) {
                            visits.SaveableStateProvider(visitKey(tab, stack.size)) {
                                val openTask: (TaskRow) -> Unit = { stack.add(Page.Task(it.key)) }
                                when (page) {
                                    Page.Drawer -> DrawerExample(model.selection, show)
                                    Page.Agenda -> Agenda(model) { stack.add(Page.Task(it)) }
                                    Page.Inbox -> OahuMount(model.inboxId)
                                    is Page.Tasks -> TaskList(model, drafts, openTask)
                                    is Page.Task -> Form {
                                        TaskDestination(model, page.key, page.schedule, linked = page.request != null) {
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
                title = { Text(if (LocalEditing.current.inline) "Rename task" else page?.title ?: tab.name, maxLines = 1) },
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
        Example(Page.Agenda.title) { open(Page.Agenda) }
        Example(Page.Inbox.title) { open(Page.Inbox) }
        Example(model.project) { open(Page.Tasks(model.project)) }
    }
}

@Composable
private fun Section(title: String) {
    Text(title, Modifier.padding(top = 8.dp).semantics { heading() }, style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary)
}

@Composable
private fun Example(title: String, open: () -> Unit) {
    Surface(onClick = open, shape = MaterialTheme.shapes.large, tonalElevation = 2.dp) {
        Text(title, Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 14.dp),
            style = MaterialTheme.typography.titleMedium)
    }
}
