package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

@Composable
internal fun Agenda(model: GalleryViewModel, open: (String) -> Unit) {
    val rows = if (model.selection == Workspace.Studio) model.studioAgenda else model.homeAgenda
    val dates = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT)
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp)) {
        item { Text("${model.openMinutes} min remaining", style = MaterialTheme.typography.titleLarge) }
        if (model.storage == StoragePhase.Saving) item { LinearProgressIndicator(Modifier.fillMaxWidth()) }
        if (model.storage == StoragePhase.Saved) item { Text("Changes saved") }
        if (rows.isEmpty()) item { Text("No appointments") }
        items(rows, key = { it.key }) { row ->
            Row(verticalAlignment = Alignment.CenterVertically) {
                Checkbox(
                    checked = row.completed,
                    onCheckedChange = { model.toggleCompleted(row.key) },
                    modifier = Modifier.semantics {
                        contentDescription = (if (row.completed) "Reopen " else "Complete ") + row.title
                    },
                )
                Surface(onClick = { open(row.key) }, modifier = Modifier.weight(1f)) {
                    Column(Modifier.padding(12.dp)) {
                        Text(row.title, style = MaterialTheme.typography.titleMedium)
                        val start = dates.format(row.start.atZone(ZoneId.systemDefault()))
                        Text("$start · ${row.minutes} min", style = MaterialTheme.typography.bodyMedium)
                        if (row.conflict) Text("Schedule conflict", color = MaterialTheme.colorScheme.error)
                    }
                }
            }
        }
    }
}
