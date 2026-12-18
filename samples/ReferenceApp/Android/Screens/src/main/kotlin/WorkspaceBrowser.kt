package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.launch

@Composable
internal fun WorkspaceMenu(selection: Workspace, select: (Workspace) -> Unit) {
    var expanded by remember { mutableStateOf(false) }
    Box {
        TextButton(onClick = { expanded = true }) {
            Text(selection.name)
            Icon(Icons.Default.ArrowDropDown, contentDescription = null)
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            for (workspace in Workspace.entries) {
                DropdownMenuItem(
                    text = { Text(workspace.name) },
                    modifier = Modifier.semantics { selected = selection == workspace },
                    trailingIcon = {
                        if (selection == workspace) Icon(Icons.Default.Check, contentDescription = null)
                    },
                    onClick = {
                        expanded = false
                        select(workspace)
                    },
                )
            }
        }
    }
}

@Composable
internal fun WorkspaceList(selection: Workspace, select: (Workspace) -> Unit, close: (() -> Unit)? = null) {
    Column(Modifier.verticalScroll(rememberScrollState()).padding(12.dp)) {
        Row(Modifier.fillMaxWidth().heightIn(min = 56.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Workspaces", Modifier.weight(1f).padding(start = 16.dp).semantics { heading() },
                style = MaterialTheme.typography.titleMedium)
            if (close != null) {
                IconButton(onClick = close) {
                    Icon(Icons.Default.Close, contentDescription = "Close workspaces")
                }
            }
        }
        for (workspace in Workspace.entries) {
            NavigationDrawerItem(
                label = { Text(workspace.name) },
                selected = selection == workspace,
                onClick = { select(workspace) },
            )
        }
    }
}

@Composable
internal fun WorkspaceDrawer(
    selection: Workspace,
    select: (Workspace) -> Unit,
    availableWidth: Dp,
    content: @Composable (() -> Unit) -> Unit,
) {
    val width = minOf(340.dp, availableWidth * 0.85f)
    val drawer = rememberDrawerState(DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    fun close() { scope.launch { drawer.close() } }

    ModalNavigationDrawer(
        drawerState = drawer,
        gesturesEnabled = drawer.isOpen,
        drawerContent = {
            ModalDrawerSheet(drawerState = drawer, modifier = Modifier.width(width)) {
                WorkspaceList(selection, { select(it); close() }, ::close)
            }
        },
    ) {
        content { scope.launch { drawer.open() } }
    }
}

@Composable
internal fun DrawerExample(selection: Workspace, show: () -> Unit) {
    Column(
        Modifier.verticalScroll(rememberScrollState()).padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text("Active workspace: ${selection.name}", style = MaterialTheme.typography.titleMedium)
        Button(onClick = show) {
            Icon(Icons.Default.Menu, contentDescription = null)
            Spacer(Modifier.width(8.dp))
            Text("Show workspaces")
        }
        Text("Choosing a workspace also changes Projects and Favorites.")
    }
}
