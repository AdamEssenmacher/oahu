package com.adamessenmacher.referenceapp

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.OahuMount

private data class Destination(val title: String, val mountId: Long)

@Composable
fun GalleryViewModelScreen(model: GalleryViewModel) {
    // Mount IDs belong to this gallery. Never restore an ID into a new activity.
    var destination by remember(model) { mutableStateOf<Destination?>(null) }
    val scroll = rememberScrollState()
    val page = destination
    BackHandler(enabled = page != null) { destination = null }
    val colors = if (isSystemInDarkTheme()) darkColorScheme(primary = Color(0xFF83D5CB))
                 else lightColorScheme(primary = Color(0xFF006B61), surface = Color(0xFFF5F8F7))
    MaterialTheme(colorScheme = colors) {
        Surface(Modifier.fillMaxSize()) {
            Column(Modifier.safeDrawingPadding()) {
                if (page == null) {
                    Gallery(model, scroll) { destination = it }
                } else {
                    TextButton(onClick = { destination = null }, modifier = Modifier.padding(horizontal = 12.dp)) {
                        Text("‹  Explore")
                    }
                    Column(
                        Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 24.dp, vertical = 12.dp),
                        verticalArrangement = Arrangement.spacedBy(16.dp),
                    ) {
                        Text(page.title, style = MaterialTheme.typography.headlineLarge, fontWeight = FontWeight.Bold)
                        OahuMount(page.mountId)
                        if (page.mountId == model.digestId) {
                            DigestDemoActions(model)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Gallery(model: GalleryViewModel, scroll: ScrollState, open: (Destination) -> Unit) {
    Column(
        Modifier.verticalScroll(scroll).padding(20.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text("OAHU", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
        Text("Explore", style = MaterialTheme.typography.displaySmall, fontWeight = FontWeight.Bold)
        Section("First steps")
        Example("Counter", model.counterId, open)
        Example("View cancellation", model.loadsId, open)
        Section("Input")
        Example("Text editing", model.editingId, open)
        Example("Password form", model.passwordFormId, open)
        Example("Dependent controls", model.controlsId, open)
        Section("Settings")
        Example("Digest settings", model.digestId, open)
        Section(model.project)
        Example("Task inbox", model.inboxId, open)
        val tasks = if (model.selection == Workspace.Studio) model.studioTasks else model.homeTasks
        for (task in tasks) {
            Example(task.title, task.mountId, open, task.isFavorite)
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
            Text("›", style = MaterialTheme.typography.headlineSmall, color = MaterialTheme.colorScheme.primary)
        }
    }
}
