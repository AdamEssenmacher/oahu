package com.adamessenmacher.oahu.compose

import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.SaveableStateRegistry
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import com.adamessenmacher.oahu.abi.OahuMounts
import java.util.UUID
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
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

    private fun show(id: Long, destinationKey: Any?) {
        val root = ComposeView(ui.activity)
        root.id = android.R.id.text1
        root.setContent {
            if (destinationKey == null) OahuMount(id) else OahuMount(id, destinationKey)
        }
        ui.activity.setContentView(root)
    }

    private fun checkRecreatedDestination(originalKey: Any, nextKey: Any, expected: Int) {
        val original = ui.runOnIdle {
            counter("original").also { show(OahuMounts.register(it), originalKey) }
        }
        ui.onNodeWithText("original 0").performClick()
        ui.onNodeWithText("original 1").assertExists()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            original.close()
            counter("restored").also { show(OahuMounts.register(it), nextKey) }
        }
        ui.onNodeWithText("restored $expected").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun recreatedDestinationRestoresItsCounterWithANewRegistration() {
        checkRecreatedDestination("detail-1", "detail-1", 1)
    }

    @Test
    fun aDifferentDestinationWithTheSameHashStartsFresh() {
        assertEquals("Aa".hashCode(), "BB".hashCode())
        checkRecreatedDestination("Aa", "BB", 0)
    }

    @Test
    fun aKeyThatCannotBeSavedStartsFreshOnRecreation() {
        data class Entry(val id: Int)
        checkRecreatedDestination(Entry(1), Entry(1), 0)
    }

    @Test
    fun defaultStateBelongsToTheRegistrationEvenWhenANewProcessReusesItsId() {
        val original = counter("original")
        val id = ui.runOnIdle { OahuMounts.register(original).also { show(it, null) } }
        ui.onNodeWithText("original 0").performClick()
        ui.activityRule.scenario.recreate()
        ui.runOnIdle { show(id, null) }
        ui.onNodeWithText("original 1").assertExists()

        ui.activityRule.scenario.recreate()
        val replacement = ui.runOnIdle {
            original.close()
            // Robolectric recreates the Activity in the same process. Reuse the numeric ID as a
            // fresh process would, while leaving the Activity's actual saved state intact.
            OahuMounts::class.java.getDeclaredField("lastId").apply {
                isAccessible = true
                setLong(null, id - 1)
            }
            counter("replacement").also {
                val reused = OahuMounts.register(it)
                assertEquals(id, reused)
                show(reused, null)
            }
        }
        ui.onNodeWithText("replacement 0").assertExists()
        ui.runOnIdle { replacement.close() }
    }

    private fun checkMountUnder(
        canBeSaved: (Any) -> Boolean,
        destinationKey: Any?,
        expectSavedContent: Boolean,
    ) {
        val screen = counter("screen")
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        val registry = SaveableStateRegistry(null, canBeSaved)
        ui.setContent {
            CompositionLocalProvider(LocalSaveableStateRegistry provides registry) {
                if (destinationKey == null) OahuMount(id) else OahuMount(id, destinationKey)
            }
        }
        ui.onNodeWithText("screen 0").performClick()
        ui.onNodeWithText("screen 1").assertExists()
        ui.runOnIdle {
            val savedValues = registry.performSave().values.flatten()
            assertEquals(expectSavedContent, savedValues.any { it is Map<*, *> })
        }
        ui.onNodeWithText("screen 1").assertExists()
        ui.runOnIdle { screen.close() }
    }

    @Test
    fun defaultKeyRendersUnderAParentThatRefusesUuids() {
        checkMountUnder({ it !is UUID }, destinationKey = null, expectSavedContent = true)
    }

    @Test
    fun unsupportedDestinationKeyRendersUnderAParentThatRefusesUuids() {
        data class Entry(val id: Int)
        checkMountUnder({ it !is UUID && it !is Entry }, destinationKey = Entry(1), expectSavedContent = true)
    }

    @Test
    fun defaultKeyRendersUnderAParentThatSavesNothing() {
        checkMountUnder({ false }, destinationKey = null, expectSavedContent = false)
    }

    @Test
    fun unsupportedDestinationKeyRendersUnderAParentThatSavesNothing() {
        data class Entry(val id: Int)
        checkMountUnder({ false }, destinationKey = Entry(1), expectSavedContent = false)
    }

    @Test
    fun defaultMountRendersUnderAParentThatOnlySavesStrings() {
        checkMountUnder({ it is String }, destinationKey = null, expectSavedContent = false)
    }

    @Test
    fun explicitStringMountRendersUnderAParentThatOnlySavesStrings() {
        checkMountUnder({ it is String }, destinationKey = "detail", expectSavedContent = false)
    }

    @Test
    fun mountKeepsEditsWhenTheParentRefusesThePopulatedStateMap() {
        checkMountUnder({ it !is Map<*, *> || it.isEmpty() }, destinationKey = "detail", expectSavedContent = false)
    }

    @Test
    fun populatedMountKeepsItsEditsWhenTheParentRegistryChanges() {
        val first = SaveableStateRegistry(null) { true }
        val rejectsPopulatedMaps = SaveableStateRegistry(null) { it !is Map<*, *> || it.isEmpty() }
        val last = SaveableStateRegistry(null) { true }
        var parent by mutableStateOf(first)
        val screen = counter("screen")
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        ui.setContent {
            CompositionLocalProvider(LocalSaveableStateRegistry provides parent) { OahuMount(id, "detail") }
        }

        ui.onNodeWithText("screen 0").performClick()
        ui.onNodeWithText("screen 1").assertExists()
        ui.runOnIdle {
            assertTrue(first.performSave().isNotEmpty())
            parent = rejectsPopulatedMaps
        }
        ui.onNodeWithText("screen 1").performClick()
        ui.onNodeWithText("screen 2").assertExists()
        ui.runOnIdle {
            assertTrue(first.performSave().isEmpty())
            assertTrue(rejectsPopulatedMaps.performSave().isEmpty())
            parent = last
        }
        ui.onNodeWithText("screen 2").assertExists()
        ui.runOnIdle {
            assertTrue(rejectsPopulatedMaps.performSave().isEmpty())
            assertTrue(last.performSave().isNotEmpty())
            screen.close()
        }
    }

    @Test
    fun registrationSelectsTheContentAndDestinationSelectsItsState() {
        val effects = mutableListOf<String>()
        val clicks = mutableListOf<String>()
        fun screen(label: String) = OahuComposeScreen(ui.activity, {}) {
            var count by rememberSaveable { mutableIntStateOf(0) }
            DisposableEffect(Unit) {
                effects += "enter $label"
                onDispose { effects += "leave $label" }
            }
            val onClick: () -> Unit = remember {
                {
                    clicks += label
                    count++
                }
            }
            BasicText("$label $count", Modifier.clickable(onClick = onClick))
        }

        val original = screen("original")
        val replacement = screen("replacement")
        var id by mutableLongStateOf(ui.runOnIdle { OahuMounts.register(original) })
        var destination by mutableStateOf("detail-1")
        ui.setContent { OahuMount(id, destinationKey = destination) }
        ui.onNodeWithText("original 0").performClick()
        ui.runOnIdle {
            id = OahuMounts.register(replacement)
            original.close()
        }
        ui.onNodeWithText("replacement 1").performClick()
        ui.onNodeWithText("replacement 2").assertExists()
        ui.runOnIdle {
            assertEquals(listOf("original", "replacement"), clicks)
            assertEquals(listOf("enter original", "leave original", "enter replacement"), effects)
            destination = "detail-2"
        }
        ui.onNodeWithText("replacement 0").assertExists()
        ui.runOnIdle { destination = "detail-1" }
        ui.onNodeWithText("replacement 0").assertExists()
        ui.runOnIdle { replacement.close() }
    }
}
