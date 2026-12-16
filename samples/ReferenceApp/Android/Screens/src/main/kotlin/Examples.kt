package com.adamessenmacher.referenceapp

import androidx.compose.material3.*
import androidx.compose.runtime.*

@Composable
fun TaskDetailViewModelScreen(model: TaskDetailViewModel) {
    Button(onClick = model::toggleFavorite) {
        Text(if (model.isFavorite) "Remove from Favorites" else "Add to Favorites")
    }
}

@Composable
fun InboxViewModelScreen(model: InboxViewModel) {
    DisposableEffect(model) { onDispose { model.cancel() } }
    model.suggestion?.let {
        Text(it)
        Button(onClick = model::accept, enabled = !model.busy) { Text("Add to project") }
    }
    model.problem?.let { Text(it) }
    Button(onClick = { model.refresh(ReplyMode.Normal) }, enabled = !model.busy) {
        Text(if (model.busy) "Refreshing…" else "Refresh inbox")
    }
}
