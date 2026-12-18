package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp

@Composable
fun CounterViewModelScreen(model: CounterViewModel) {
    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(16.dp)) {
        Surface(Modifier.fillMaxWidth(), shape = MaterialTheme.shapes.extraLarge, tonalElevation = 3.dp) {
            Column(Modifier.padding(32.dp).semantics(mergeDescendants = true) {
                liveRegion = LiveRegionMode.Polite
            }, horizontalAlignment = Alignment.CenterHorizontally) {
                Text("Count", style = MaterialTheme.typography.labelLarge)
                Text(model.count.toString(), style = MaterialTheme.typography.displayLarge,
                    color = MaterialTheme.colorScheme.primary, fontWeight = FontWeight.Bold)
            }
        }
        Button(onClick = model::increment, modifier = Modifier.fillMaxWidth()) { Text("Increment") }
        OutlinedButton(onClick = model::reset, modifier = Modifier.fillMaxWidth()) { Text("Reset") }
    }
}
