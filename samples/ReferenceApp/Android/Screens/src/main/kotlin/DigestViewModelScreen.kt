package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp

@Composable
fun DigestViewModelScreen(model: DigestViewModel) {
    Text("Delivery", style = MaterialTheme.typography.titleSmall)
    Row(
        Modifier.fillMaxWidth().toggleable(
            value = model.daily,
            role = Role.Switch,
            onValueChange = { model.daily = it },
        ),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text("Daily digest", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
        Switch(checked = model.daily, onCheckedChange = null)
    }
    Text(model.summary)
    Button(onClick = model::save, enabled = model.canSave) { Text("Save frequency") }

    HorizontalDivider()
    Text("Current devices", style = MaterialTheme.typography.titleSmall)
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        for (device in model.devices) {
            key(device.key) { Text(device.name) }
        }
    }
}

// The gallery changes the original .NET model from outside the reusable form.
@Composable
internal fun DigestDemoActions(gallery: GalleryViewModel) {
    Surface(shape = MaterialTheme.shapes.large, tonalElevation = 2.dp) {
        Column(Modifier.fillMaxWidth().padding(16.dp)) {
            Text("Changes from outside the form", style = MaterialTheme.typography.titleMedium)
            TextButton(onClick = gallery::applyPreset) { Text("Apply preset") }
            if (gallery.previousDevices.isNotEmpty()) {
                TextButton(onClick = gallery::updatePreviousDevices) { Text("Update previous devices") }
                Text(
                    "Previous: ${gallery.previousDevices}",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            TextButton(onClick = gallery::updateCurrentDevices) { Text("Update current devices") }
        }
    }
}
