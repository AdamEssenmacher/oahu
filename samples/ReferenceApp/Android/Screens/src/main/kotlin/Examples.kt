package com.adamessenmacher.referenceapp

import androidx.compose.material3.*
import androidx.compose.runtime.*

@Composable
fun TaskDetailViewModelScreen(model: TaskDetailViewModel) {
    Button(onClick = model::toggleFavorite) {
        Text(if (model.isFavorite) "Remove from Favorites" else "Add to Favorites")
    }
}
