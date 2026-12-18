package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun InboxViewModelScreen(model: InboxViewModel) {
    var completions by rememberSaveable { mutableIntStateOf(0) }
    var heldReturns by rememberSaveable { mutableIntStateOf(0) }
    var pulling by remember(model) { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    LaunchedEffect(model) {
        model.finished.collect { outcome ->
            if (outcome == RefreshOutcome.Succeeded) completions++
        }
    }
    // The workspace keeps the mount. Stop button requests too when this placement leaves.
    DisposableEffect(model) { onDispose { model.cancel() } }

    PullToRefreshBox(
        isRefreshing = pulling,
        onRefresh = {
            scope.launch {
                pulling = true
                try {
                    model.awaitRefresh(ReplyMode.Normal)
                } finally {
                    pulling = false
                }
            }
        },
    ) {
        Column(
            Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text("Suggestion", style = MaterialTheme.typography.titleMedium)
            Text("Completed refreshes: $completions", style = MaterialTheme.typography.bodyMedium)
            val suggestion = model.suggestion
            if (suggestion == null) {
                Text("Pull down to fetch a task.")
            } else {
                Text(suggestion, Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                    style = MaterialTheme.typography.headlineSmall)
                Button(onClick = model::accept, enabled = !model.busy) { Text("Add to project") }
            }
            model.problem?.let {
                Text(it, Modifier.semantics { liveRegion = LiveRegionMode.Polite }, color = MaterialTheme.colorScheme.error)
            }
            OutlinedButton(onClick = { model.refresh(ReplyMode.Normal) }) {
                Text(if (model.problem == null) "Refresh inbox" else "Retry")
            }
            if (model.busy) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    if (!pulling) CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 3.dp)
                    Text("Refreshing inbox", Modifier.weight(1f))
                    TextButton(onClick = model::cancel) { Text("Cancel") }
                }
            }
            Surface(shape = MaterialTheme.shapes.large, tonalElevation = 2.dp) {
                Column(Modifier.fillMaxWidth().padding(16.dp)) {
                    Text("Example controls", style = MaterialTheme.typography.titleMedium)
                    val action = Modifier.heightIn(min = 52.dp)
                    TextButton(onClick = { model.refresh(ReplyMode.Offline) }, modifier = action) {
                        Text("Simulate offline")
                    }
                    if (model.holding) {
                        TextButton(onClick = model::releaseReply, modifier = action) { Text("Release reply") }
                    } else {
                        TextButton(modifier = action, onClick = {
                            scope.launch {
                                model.awaitRefresh(ReplyMode.Held)
                                heldReturns++
                            }
                        }) { Text("Hold next reply") }
                    }
                    Text("Held calls returned: $heldReturns", style = MaterialTheme.typography.bodyMedium)
                    Text(
                        "Hold a reply, refresh again, then release the older reply. The newer task should stay.",
                        Modifier.padding(top = 8.dp),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        }
    }
}
