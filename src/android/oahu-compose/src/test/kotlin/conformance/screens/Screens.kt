package conformance.screens

import android.graphics.BitmapFactory
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.FilterQuality
import androidx.compose.ui.graphics.asImageBitmap
import com.adamessenmacher.oahu.runtime.OahuBytes
import kotlinx.coroutines.launch

// The app's screens, written beside the generated models, which the generated providers call by name.

@Composable
public fun WelcomeScreen(model: Welcome) {
    BasicText(model.greeting)
}

@Composable
public fun ContextScreen(model: Context) {
    BasicText("Shown ${model.shown}")
}

@Composable
public fun EditorScreen(model: Editor) {
    EditorDetails(model, onLoaded = {})
    EditorContent(model, onDone = {})
}

// The Kotlin examples of docs/contracts.md, Awaiting a call and Cancelling an awaited call, as the page writes them.

@Composable
fun EditorContent(model: Editor, onDone: () -> Unit) {
    val scope = rememberCoroutineScope()
    BasicText(
        "Save",
        Modifier.clickable {
            scope.launch {
                model.awaitSave()
                if (model.status == SaveStatus.Saved) onDone()
            }
        },
    )
}

@Composable
fun EditorDetails(model: Editor, onLoaded: () -> Unit) {
    LaunchedEffect(Unit) {
        model.awaitLoad()
        onLoaded()
    }
}

// The Kotlin example of docs/contracts.md, Bytes, as the page writes it.

@Composable
fun QrCode(bytes: OahuBytes) {
    val image = remember(bytes) {
        val array = bytes.toByteArray()
        BitmapFactory.decodeByteArray(array, 0, array.size)?.asImageBitmap()
    }
    if (image != null) {
        Image(bitmap = image, contentDescription = null, filterQuality = FilterQuality.None)
    }
}
