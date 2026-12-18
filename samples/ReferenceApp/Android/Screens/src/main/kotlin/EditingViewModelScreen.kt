package com.adamessenmacher.referenceapp

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.TextFieldLineLimits
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.rememberOahuTextFieldState

@Composable
fun EditingViewModelScreen(model: EditingViewModel) {
    var searching by remember(model) { mutableStateOf(false) }
    BackHandler(enabled = searching) { searching = false }
    if (searching) {
        Search(model) { searching = false }
        return
    }

    val title = rememberOahuTextFieldState(model::title)
    val notes = rememberOahuTextFieldState(model::notes)
    val keyboard = KeyboardOptions(autoCorrectEnabled = false)

    Text("Edit policy", style = MaterialTheme.typography.titleSmall)
    FlowRow(Modifier.fillMaxWidth().selectableGroup(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        for (policy in EditPolicy.entries) {
            FilterChip(
                selected = model.policy == policy,
                onClick = { model.policy = policy },
                label = { Text(policy.name) },
            )
        }
    }
    OutlinedTextField(
        state = title.state,
        inputTransformation = title.inputTransformation,
        modifier = Modifier.fillMaxWidth(),
        label = { Text("Title") },
        lineLimits = TextFieldLineLimits.SingleLine,
        keyboardOptions = keyboard.copy(imeAction = ImeAction.Done),
        onKeyboardAction = { performDefaultAction ->
            model.save()
            performDefaultAction()
        },
    )
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.End)) {
        OutlinedButton(onClick = model::replaceTitle) { Text("Replace from C#") }
        Button(onClick = model::save) { Text("Save") }
    }
    Text("Managed: ${model.title}")
    Text("Saved: ${model.savedTitle}")
    OutlinedTextField(
        state = notes.state,
        inputTransformation = notes.inputTransformation.observeDelivery("OahuNotes", "onetw\n") { model.notes },
        modifier = Modifier.fillMaxWidth(),
        label = { Text("Notes") },
        lineLimits = TextFieldLineLimits.MultiLine(minHeightInLines = 2, maxHeightInLines = 5),
        keyboardOptions = keyboard,
    )
    FilledTonalButton(onClick = { searching = true }, modifier = Modifier.fillMaxWidth()) { Text("Search") }
}

@Composable
private fun Search(model: EditingViewModel, close: () -> Unit) {
    val query = rememberOahuTextFieldState(model::query)
    OutlinedTextField(
        state = query.state,
        inputTransformation = query.inputTransformation.observeDelivery("OahuSearch", "map") { model.query },
        modifier = Modifier.fillMaxWidth(),
        label = { Text("Search") },
        lineLimits = TextFieldLineLimits.SingleLine,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search, autoCorrectEnabled = false),
    )
    Text("Query: ${model.query}")
    for (title in listOf("Atlas", "Field guide", "Pocket map")) {
        if (title.contains(model.query, ignoreCase = true)) Text(title)
    }
    TextButton(onClick = close, modifier = Modifier.fillMaxWidth()) { Text("Close search") }
}
