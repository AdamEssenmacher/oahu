package com.adamessenmacher.referenceapp

import androidx.compose.material3.*
import androidx.compose.runtime.*

@Composable
fun ControlsViewModelScreen(model: ControlsViewModel) {
    Text(model.summary)
    if (!model.allowed) Button(onClick = model::grant) { Text("Allow alerts") }
    Text("Alerts")
    Switch(checked = model.enabled, onCheckedChange = { model.enabled = it }, enabled = model.allowed)
    if (model.enabled) {
        Text("Volume")
        Slider(value = model.volume.toFloat(), onValueChange = { model.volume = it.toDouble() },
            valueRange = 0f..model.limit.toFloat())
        OutlinedButton(onClick = model::lowerLimit) { Text("Lower limit") }
    }
    TextButton(onClick = model::reset) { Text("Reset") }
}

@Composable
fun DigestViewModelScreen(model: DigestViewModel) {
    Text(model.summary)
    Text("Daily digest")
    Switch(checked = model.daily, onCheckedChange = { model.daily = it })
    Button(onClick = model::save, enabled = model.canSave) { Text("Save") }
}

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

@Composable
fun LoadsViewModelScreen(model: LoadsViewModel) {
    var visible by remember(model) { mutableStateOf(false) }
    var returns by remember(model) { mutableIntStateOf(0) }
    LaunchedEffect(model) { model.awaitLoadDetails() }
    Text("Hide the preview during loading, then finish details to release cleanup.")
    Text("Details: ${model.details}")
    Button(onClick = model::finishDetails, enabled = model.details == LoadPhase.Loading) { Text("Finish details") }
    Text("Preview: ${model.preview}")
    Text("Preview calls returned: $returns")
    Button(onClick = { visible = !visible },
        enabled = visible || (model.preview != LoadPhase.CleaningUp && model.preview != LoadPhase.Loading)) {
        Text(if (visible) "Hide preview" else "Show preview")
    }
    if (visible) {
        LaunchedEffect(model) {
            try {
                model.awaitLoadPreview()
            } finally {
                returns++
            }
        }
        OutlinedButton(onClick = model::finishPreview, enabled = model.preview == LoadPhase.Loading) {
            Text("Finish preview")
        }
    }
}
