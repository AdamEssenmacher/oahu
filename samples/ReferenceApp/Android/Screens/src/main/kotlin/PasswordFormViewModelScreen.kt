package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.input.TextObfuscationMode
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.adamessenmacher.oahu.compose.rememberOahuTextFieldState

@Composable
fun PasswordFormViewModelScreen(model: PasswordFormViewModel) {
    val password = rememberOahuTextFieldState(model::password)
    val confirmation = rememberOahuTextFieldState(model::confirmation)
    val nextField = remember { FocusRequester() }
    val focus = LocalFocusManager.current
    var revealed by remember(model) { mutableStateOf(false) }
    val keyboard = KeyboardOptions(keyboardType = KeyboardType.Password, autoCorrectEnabled = false)

    // The gallery keeps the managed model mounted after this form leaves composition.
    DisposableEffect(model) { onDispose { model.reset() } }

    Text("Use sample text only", style = MaterialTheme.typography.titleSmall)
    OutlinedSecureTextField(
        state = password.state,
        inputTransformation = password.inputTransformation,
        modifier = Modifier.fillMaxWidth(),
        label = { Text("Password") },
        textObfuscationMode = if (revealed) TextObfuscationMode.Visible else TextObfuscationMode.Hidden,
        keyboardOptions = keyboard.copy(imeAction = ImeAction.Next),
        onKeyboardAction = { nextField.requestFocus() },
    )
    OutlinedSecureTextField(
        state = confirmation.state,
        inputTransformation = confirmation.inputTransformation,
        modifier = Modifier.fillMaxWidth().focusRequester(nextField),
        label = { Text("Confirm password") },
        textObfuscationMode = TextObfuscationMode.Hidden,
        keyboardOptions = keyboard.copy(imeAction = ImeAction.Done),
        onKeyboardAction = { focus.clearFocus() },
    )
    TextButton(onClick = { revealed = !revealed }, modifier = Modifier.fillMaxWidth()) {
        Text(if (revealed) "Hide password" else "Show password")
    }
    Text("Submit checks that both entries match and clears them. No account is created.",
        style = MaterialTheme.typography.bodyMedium)
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.End)) {
        OutlinedButton(
            enabled = !model.isEmpty,
            onClick = {
                revealed = false
                model.reset()
            },
        ) { Text("Reset") }
        Button(
            enabled = model.canSubmit,
            onClick = {
                model.submit()
                revealed = false
                focus.clearFocus()
            },
        ) { Text("Submit") }
    }
}
