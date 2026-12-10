package com.adamessenmacher.oahu.compose

import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import com.adamessenmacher.oahu.abi.OahuMounts
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class MountSavedStateTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    private fun counter(label: String) = OahuComposeScreen(ui.activity, {}) {
        var count by rememberSaveable { mutableIntStateOf(0) }
        BasicText("$label $count", Modifier.clickable { count++ })
    }

    private fun showDetail(label: String): OahuComposeScreen {
        val screen = counter(label)
        val id = OahuMounts.register(screen)
        val root = ComposeView(ui.activity)
        root.id = android.R.id.text1
        root.setContent { OahuMount(id, destinationKey = "detail-1") }
        ui.activity.setContentView(root)
        return screen
    }

    @Test
    fun recreatedDestinationRestoresItsCounterWithANewRegistration() {
        val original = ui.runOnIdle { showDetail("original") }
        ui.onNodeWithText("original 0").performClick()
        ui.onNodeWithText("original 1").assertExists()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            original.close()
            showDetail("restored")
        }
        ui.onNodeWithText("restored 1").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun registrationSelectsTheContentAndDestinationSelectsItsState() {
        val original = counter("original")
        val replacement = counter("replacement")
        var id by mutableLongStateOf(ui.runOnIdle { OahuMounts.register(original) })
        var destination by mutableStateOf("detail-1")
        ui.setContent { OahuMount(id, destinationKey = destination) }
        ui.onNodeWithText("original 0").performClick()
        ui.runOnIdle {
            id = OahuMounts.register(replacement)
            original.close()
        }
        ui.onNodeWithText("replacement 1").assertExists()
        ui.runOnIdle { destination = "detail-2" }
        ui.onNodeWithText("replacement 0").assertExists()
        ui.runOnIdle { replacement.close() }
    }
}
