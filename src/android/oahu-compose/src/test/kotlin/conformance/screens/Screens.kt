package conformance.screens

import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable

// The app's screens, written beside the generated models, which the generated providers call by name.

@Composable
public fun WelcomeScreen(model: Welcome) {
    BasicText(model.greeting)
}

@Composable
public fun ContextScreen(model: Context) {
    BasicText("Shown ${model.shown}")
}
