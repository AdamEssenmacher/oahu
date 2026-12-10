package com.adamessenmacher.oahu.compose

import android.os.Looper
import android.view.ViewGroup
import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import java.time.Duration
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class ContainerRootDetachTest {
    @Test
    fun rememberedEditSurvivesWhileTheActivityContentRootStaysAttached() {
        // Use the activity's window recomposer. A Compose test rule supplies its own.
        val controller = Robolectric.buildActivity(ComponentActivity::class.java).setup()
        try {
            checkDetach(controller.get(), keepRootAttached = true)
            checkDetach(controller.get(), keepRootAttached = false)
        } finally {
            controller.pause().stop().destroy()
        }
    }

    private fun checkDetach(activity: ComponentActivity, keepRootAttached: Boolean) {
        lateinit var draft: MutableState<String>
        var disposals = 0
        val handle = OahuComposeScreen(activity, {}) {
            val state = remember { mutableStateOf("") }
            SideEffect { draft = state }
            DisposableEffect(Unit) { onDispose { disposals++ } }
        }
        try {
            val view = handle.view
            view.id = android.R.id.text1
            if (keepRootAttached) {
                val root = FrameLayout(activity)
                activity.setContentView(root)
                root.addView(view)
            } else {
                activity.setContentView(view)
            }

            val main = shadowOf(Looper.getMainLooper())
            val frames = Duration.ofMillis(100)
            main.idleFor(frames)
            draft.value = "edited"
            val parent = view.parent as ViewGroup
            parent.removeView(view)
            main.idleFor(frames)
            parent.addView(view)
            main.idleFor(frames)

            assertEquals(if (keepRootAttached) "edited" else "", draft.value)
            assertEquals(if (keepRootAttached) 0 else 1, disposals)
        } finally {
            handle.close()
        }
    }
}
