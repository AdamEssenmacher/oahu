package com.adamessenmacher.referenceapp

import androidx.compose.material3.*
import androidx.compose.runtime.*
import com.adamessenmacher.oahu.compose.rememberOahuTextFieldState

@Composable
fun EditingViewModelScreen(model: EditingViewModel) {
    val title = rememberOahuTextFieldState(model::title)
    OutlinedTextField(state = title.state, inputTransformation = title.inputTransformation, label = { Text("Title") })
    Text("Managed: ${model.title}")
    Text("Saved: ${model.savedTitle}")
    for (policy in EditPolicy.entries) {
        FilterChip(selected = model.policy == policy, onClick = { model.policy = policy }, label = { Text(policy.name) })
    }
    Button(onClick = model::save) { Text("Save") }
    OutlinedButton(onClick = model::replaceTitle) { Text("Replace from C#") }
}

@Composable
fun PasswordFormViewModelScreen(model: PasswordFormViewModel) {
    val first = rememberOahuTextFieldState(model::password)
    val second = rememberOahuTextFieldState(model::confirmation)
    DisposableEffect(model) { onDispose { model.reset() } }
    Text("Try matching sample values. Use disposable text only.")
    OutlinedSecureTextField(state = first.state, inputTransformation = first.inputTransformation, label = { Text("Password") })
    OutlinedSecureTextField(state = second.state, inputTransformation = second.inputTransformation, label = { Text("Confirm password") })
    Button(onClick = model::submit, enabled = model.canSubmit) { Text("Submit and clear") }
}

@Composable
fun ControlsViewModelScreen(model: ControlsViewModel) {
    Text(model.summary)
    if (!model.allowed) Button(onClick = model::grant) { Text("Allow alerts") }
    Text("Alerts")
    Switch(checked = model.enabled, onCheckedChange = { model.enabled = it }, enabled = model.allowed)
    if (model.enabled) {
        Text("Volume")
        Slider(value = model.volume.toFloat(), onValueChange = { model.volume = it.toDouble() },
            valueRange = 0f..model.limit.toFloat())
        OutlinedButton(onClick = model::lowerLimit) { Text("Lower limit") }
    }
    TextButton(onClick = model::reset) { Text("Reset") }
}

@Composable
fun DigestViewModelScreen(model: DigestViewModel) {
    Text(model.summary)
    Text("Daily digest")
    Switch(checked = model.daily, onCheckedChange = { model.daily = it })
    Button(onClick = model::save, enabled = model.canSave) { Text("Save") }
}

@Composable
fun TaskDetailViewModelScreen(model: TaskDetailViewModel) {
    Button(onClick = model::toggleFavorite) {
        Text(if (model.isFavorite) "Remove from Favorites" else "Add to Favorites")
    }
}

@Composable
fun InboxViewModelScreen(model: InboxViewModel) {
    DisposableEffect(model) { onDispose { model.cancel() } }
    model.suggestion?.let {
        Text(it)
        Button(onClick = model::accept, enabled = !model.busy) { Text("Add to project") }
    }
    model.problem?.let { Text(it) }
    Button(onClick = { model.refresh(ReplyMode.Normal) }, enabled = !model.busy) {
        Text(if (model.busy) "Refreshing…" else "Refresh inbox")
    }
}

@Composable
fun LoadsViewModelScreen(model: LoadsViewModel) {
    var visible by remember(model) { mutableStateOf(false) }
    var returns by remember(model) { mutableIntStateOf(0) }
    LaunchedEffect(model) { model.awaitLoadDetails() }
    Text("Hide the preview during loading, then finish details to release cleanup.")
    Text("Details: ${model.details}")
    Button(onClick = model::finishDetails, enabled = model.details == LoadPhase.Loading) { Text("Finish details") }
    Text("Preview: ${model.preview}")
    Text("Preview calls returned: $returns")
    Button(onClick = { visible = !visible },
        enabled = visible || (model.preview != LoadPhase.CleaningUp && model.preview != LoadPhase.Loading)) {
        Text(if (visible) "Hide preview" else "Show preview")
    }
    if (visible) {
        LaunchedEffect(model) {
            try {
                model.awaitLoadPreview()
            } finally {
                returns++
            }
        }
        OutlinedButton(onClick = model::finishPreview, enabled = model.preview == LoadPhase.Loading) {
            Text("Finish preview")
        }
    }
}
