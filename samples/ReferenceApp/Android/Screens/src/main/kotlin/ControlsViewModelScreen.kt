package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp

@Composable
fun ControlsViewModelScreen(model: ControlsViewModel) {
    // Keep the switch interactive so C# can refuse the edit before permission is granted.
    Row(
        Modifier.fillMaxWidth().toggleable(
            value = model.enabled,
            role = Role.Switch,
            onValueChange = { model.enabled = it },
        ),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text("Alerts", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
        Switch(checked = model.enabled, onCheckedChange = null)
    }
    if (!model.allowed) {
        Text("Permission is simulated. Try turning alerts on before granting it.")
        Button(onClick = model::grant) { Text("Allow alerts") }
    }

    if (model.enabled) {
        Text("Delivery", style = MaterialTheme.typography.titleSmall)
        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
            Delivery.entries.forEachIndexed { index, frequency ->
                SegmentedButton(
                    selected = model.frequency == frequency,
                    onClick = { model.frequency = frequency },
                    shape = SegmentedButtonDefaults.itemShape(index, Delivery.entries.size),
                ) { Text(frequency.name) }
            }
        }
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text("Plays: ${model.repeats}", Modifier.weight(1f))
            IconButton(enabled = model.repeats > 1, onClick = { model.repeats-- }) {
                Text("−", Modifier.semantics { contentDescription = "Decrease plays" },
                    style = MaterialTheme.typography.headlineSmall)
            }
            IconButton(enabled = model.repeats < 5, onClick = { model.repeats++ }) {
                Text("+", Modifier.semantics { contentDescription = "Increase plays" },
                    style = MaterialTheme.typography.headlineSmall)
            }
        }
        HorizontalDivider()
        Column {
            Text("Volume: ${model.volume.toInt()}%", style = MaterialTheme.typography.titleSmall)
            Slider(
                value = model.volume.toFloat(),
                onValueChange = { model.volume = it.toDouble() },
                valueRange = 0f..model.limit.toFloat(),
                modifier = Modifier.semantics {
                    contentDescription = "Volume"
                    stateDescription = "${model.volume.toInt()} percent"
                },
            )
            Text("Maximum: ${model.limit.toInt()}%")
            TextButton(onClick = model::lowerLimit, enabled = model.limit > 30) {
                Text("Lower maximum to 30%")
            }
        }
    }

    Surface(shape = MaterialTheme.shapes.large, tonalElevation = 2.dp) {
        Column(Modifier.fillMaxWidth().padding(16.dp)) {
            Text("Summary", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.primary)
            Text(model.summary, style = MaterialTheme.typography.titleMedium)
        }
    }
    OutlinedButton(onClick = model::reset, modifier = Modifier.fillMaxWidth()) { Text("Reset") }
}
