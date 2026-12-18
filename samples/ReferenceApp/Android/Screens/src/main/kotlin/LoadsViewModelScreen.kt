package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp

@Composable
fun LoadsViewModelScreen(model: LoadsViewModel) {
    var showingPreview by remember(model) { mutableStateOf(false) }
    var returns by remember(model) { mutableIntStateOf(0) }

    LaunchedEffect(model) { model.awaitLoadDetails() }

    Text(
        "Show the preview, then hide it while both loads are running. Finish details to let preview cleanup complete.",
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
    Text("Details: ${model.details.label}", style = MaterialTheme.typography.titleMedium)
    OutlinedButton(onClick = model::finishDetails, enabled = model.details == LoadPhase.Loading) {
        Text("Finish details")
    }
    HorizontalDivider()
    Text("Preview: ${model.preview.label}", style = MaterialTheme.typography.titleMedium)
    Text("Preview calls returned: $returns")
    Button(
        onClick = { showingPreview = !showingPreview },
        enabled = showingPreview || (model.preview != LoadPhase.CleaningUp && model.preview != LoadPhase.Loading),
    ) {
        Text(if (showingPreview) "Hide preview" else "Show preview")
    }
    if (showingPreview) {
        // Removing this branch cancels only the preview. The parent keeps counting.
        LaunchedEffect(model) {
            try {
                model.awaitLoadPreview()
            } finally {
                returns++
            }
        }
        if (model.preview == LoadPhase.Loaded) {
            Surface(shape = MaterialTheme.shapes.large, tonalElevation = 2.dp) {
                Text("Coastal trail", Modifier.fillMaxWidth().padding(16.dp), style = MaterialTheme.typography.titleMedium)
            }
        } else {
            OutlinedButton(onClick = model::finishPreview, enabled = model.preview == LoadPhase.Loading) {
                Text("Finish preview")
            }
        }
    }
}

private val LoadPhase.label: String
    get() = when (this) {
        LoadPhase.Idle -> "Idle"
        LoadPhase.Loading -> "Loading"
        LoadPhase.CleaningUp -> "Cleaning up"
        LoadPhase.Cancelled -> "Cancelled"
        LoadPhase.Loaded -> "Loaded"
    }
