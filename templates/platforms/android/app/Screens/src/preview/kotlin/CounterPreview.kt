package com.example.app__APPID__

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.tooling.preview.Preview

@Preview(showBackground = true)
@Composable
private fun CounterPreview() {
    val model = remember { CounterViewModelPreviews.Incremented.model() }
    CounterViewModelScreen(model)
}
