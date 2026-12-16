package com.example.gradlemoduleapp

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics

/**
 * The counter's screen: a bar as long as the count's last digit, which a tap increments. Each count it shows is saved,
 * and the bar is grey until its count's save has ended: a newer count cancels the effect that waits for an older one's.
 */
@Composable
fun CounterViewModelScreen(model: CounterViewModel) {
    val count = model.count
    var saved by remember(model) { mutableStateOf<Int?>(null) }
    LaunchedEffect(model, count) {
        model.awaitSave()
        saved = count
    }
    val color = if (saved == count) Color.Blue else Color.Gray
    Layout(
        content = {},
        modifier = Modifier
            .semantics { contentDescription = "The counter" }
            // A tap is a press, maybe moves, and a release: the release alone increments, once a tap.
            .pointerInput(model) { awaitPointerEventScope { while (true) { if (awaitPointerEvent().type == PointerEventType.Release) model.increment() } } }
            .drawBehind { drawRect(color, size = size.copy(width = size.width * (count % 10) / 10f)) },
    ) { _, constraints -> layout(constraints.maxWidth, constraints.minHeight) {} }
}
