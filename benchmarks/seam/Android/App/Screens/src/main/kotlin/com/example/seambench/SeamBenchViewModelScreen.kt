package com.example.seambench

import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue

/**
 * The benchmark's screen, which the generated provider shows. It reads none of the model's streams, so nothing the run
 * changes recomposes it, and runs the driver once it is composed.
 */
@Composable
fun SeamBenchViewModelScreen(model: SeamBenchViewModel) {
    var progress by remember { mutableStateOf("Starting") }
    LaunchedEffect(model) { Driver.run(model) { progress = it } }
    BasicText(progress)
}
