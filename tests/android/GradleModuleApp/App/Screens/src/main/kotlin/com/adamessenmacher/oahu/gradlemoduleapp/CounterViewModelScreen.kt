package com.adamessenmacher.oahu.gradlemoduleapp

import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics

/** The counter's screen: a bar as long as the count's last digit, which a tap increments. */
@Composable
fun CounterViewModelScreen(model: CounterViewModel) {
    val count = model.count
    Layout(
        content = {},
        modifier = Modifier
            .semantics { contentDescription = "The counter" }
            .pointerInput(model) { awaitPointerEventScope { while (true) { awaitPointerEvent(); model.increment() } } }
            .drawBehind { drawRect(Color.Blue, size = size.copy(width = size.width * (count % 10) / 10f)) },
    ) { _, constraints -> layout(constraints.maxWidth, constraints.minHeight) {} }
}
