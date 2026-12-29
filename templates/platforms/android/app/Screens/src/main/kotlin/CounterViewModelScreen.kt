package com.example.app__APPID__

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp

@Composable
fun CounterViewModelScreen(model: CounterViewModel) {
    MaterialTheme {
        Surface(Modifier.fillMaxSize()) {
            Column(
                modifier = Modifier.safeDrawingPadding(),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(20.dp, Alignment.CenterVertically)
            ) {
                Text("Count", style = MaterialTheme.typography.titleLarge)
                Text(model.count.toString(), style = MaterialTheme.typography.displayLarge)
                Button(onClick = model::increment) { Text("Increment") }
                OutlinedButton(onClick = model::reset) { Text("Reset") }
            }
        }
    }
}
