package com.adamessenmacher.referenceapp

import android.content.res.Configuration.UI_MODE_NIGHT_YES
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp

@Preview(name = "Light", widthDp = 360, heightDp = 690)
@Preview(name = "Dark", widthDp = 360, heightDp = 690, uiMode = UI_MODE_NIGHT_YES)
@Composable
private fun WeeklyAlerts() {
    val model = remember { ControlsViewModelPreviews.WeeklyAlerts.model() }

    MaterialTheme(colorScheme = if (isSystemInDarkTheme()) darkColorScheme() else lightColorScheme()) {
        Surface(Modifier.fillMaxSize()) {
            Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
                Text("Dependent controls", style = MaterialTheme.typography.headlineMedium)
                ControlsViewModelScreen(model)
            }
        }
    }
}
