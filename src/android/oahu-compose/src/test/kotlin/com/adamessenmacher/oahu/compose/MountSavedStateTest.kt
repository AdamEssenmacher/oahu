package com.adamessenmacher.oahu.compose

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.SaveableStateRegistry
import androidx.compose.runtime.saveable.Saver
import androidx.compose.runtime.saveable.autoSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.Lifecycle
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.compose.LocalSavedStateRegistryOwner
import com.adamessenmacher.oahu.compose.abi.OahuMounts
import java.util.UUID
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertThrows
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

    private fun checkDestinationThatLeavesAndReturns(destinationKey: Any, expected: Int) {
        val screen = counter("screen")
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        var shown by mutableStateOf(true)
        ui.setContent {
            // A host keeps a back-stack entry's saveable state while the entry is off screen.
            val backStack = rememberSaveableStateHolder()
            if (shown) backStack.SaveableStateProvider("entry") { OahuMount(id, destinationKey) }
        }
        ui.onNodeWithText("screen 0").performClick()
        ui.onNodeWithText("screen 1").assertExists()
        ui.runOnIdle { shown = false }
        ui.onNodeWithText("screen 1").assertDoesNotExist()
        ui.runOnIdle { shown = true }
        ui.onNodeWithText("screen $expected").assertExists()
        ui.runOnIdle { screen.close() }
    }

    @Test
    fun aSaveableKeyKeepsItsCounterWhenTheMountLeavesAndReturns() {
        checkDestinationThatLeavesAndReturns("detail-1", 1)
    }

    @Test
    fun aKeyThatCannotBeSavedStartsFreshWhenTheMountLeavesAndReturns() {
        data class Entry(val id: Int)
        checkDestinationThatLeavesAndReturns(Entry(1), 0)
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

    private fun mountUnder(registry: SaveableStateRegistry, id: Long, destinationKey: Any?) {
        ui.setContent {
            CompositionLocalProvider(LocalSaveableStateRegistry provides registry) {
                if (destinationKey == null) OahuMount(id) else OahuMount(id, destinationKey)
            }
        }
    }

    private fun checkGeneratedKeyIsSaved(canBeSaved: (Any) -> Boolean, destinationKey: Any?) {
        val screen = counter("screen")
        val registry = SaveableStateRegistry(null, canBeSaved)
        mountUnder(registry, ui.runOnIdle { OahuMounts.register(screen) }, destinationKey)
        ui.onNodeWithText("screen 0").performClick()
        ui.onNodeWithText("screen 1").assertExists()
        ui.runOnIdle {
            assertTrue(registry.performSave().values.flatten().any { it is Map<*, *> })
            screen.close()
        }
    }

    @Test
    fun defaultKeyIsSavedUnderAParentThatRefusesUuids() {
        checkGeneratedKeyIsSaved({ it !is UUID }, destinationKey = null)
    }

    @Test
    fun unsupportedDestinationKeyIsSavedUnderAParentThatRefusesUuids() {
        data class Entry(val id: Int)
        checkGeneratedKeyIsSaved({ it !is UUID && it !is Entry }, destinationKey = Entry(1))
    }

    // The mount asks of its parent what a state holder asks. These two fail the same way.
    private val refusesStrings = SaveableStateRegistry(null) { it !is String }

    @Test
    fun aStateHolderFailsUnderAParentThatRefusesItsKey() {
        assertThrows(IllegalArgumentException::class.java) {
            ui.setContent {
                CompositionLocalProvider(LocalSaveableStateRegistry provides refusesStrings) {
                    rememberSaveableStateHolder().SaveableStateProvider("detail") {}
                }
            }
            ui.waitForIdle()
        }
    }

    @Test
    fun aMountFailsLikeAStateHolderUnderAParentThatRefusesItsKey() {
        val screen = counter("screen")
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        try {
            assertThrows(IllegalArgumentException::class.java) {
                mountUnder(refusesStrings, id, "detail")
                ui.waitForIdle()
            }
        } finally {
            ui.runOnIdle { screen.close() }
        }
    }

    @Test
    fun aMountSavesLikeAStateHolderUnderAParentThatRefusesMutableState() {
        val canBeSaved = { value: Any -> value !is MutableState<*> }
        val holderParent = SaveableStateRegistry(null, canBeSaved)
        val mountParent = SaveableStateRegistry(null, canBeSaved)
        val screen = OahuComposeScreen(ui.activity, {}) { BasicText(rememberSaveable { "mount draft" }) }
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        ui.setContent {
            Column {
                CompositionLocalProvider(LocalSaveableStateRegistry provides holderParent) {
                    rememberSaveableStateHolder().SaveableStateProvider("detail") {
                        BasicText(rememberSaveable { "holder draft" })
                    }
                }
                CompositionLocalProvider(LocalSaveableStateRegistry provides mountParent) { OahuMount(id, "detail") }
            }
        }
        ui.onNodeWithText("holder draft").assertExists()
        ui.onNodeWithText("mount draft").assertExists()
        ui.runOnIdle {
            fun SaveableStateRegistry.savesAPopulatedMap() =
                performSave().values.flatten().any { it is Map<*, *> && it.isNotEmpty() }
            assertTrue(holderParent.savesAPopulatedMap())
            assertTrue(mountParent.savesAPopulatedMap())
            screen.close()
        }
    }

    @Test
    fun aMountChangesDestinationLikeAStateHolderWhenTheNewParentRefusesTheOldKey() {
        val oldKey: Any = UUID.randomUUID()
        val accepting = SaveableStateRegistry(null) { true }
        val refusesUuids = SaveableStateRegistry(null) { it !is UUID }
        var parent by mutableStateOf(accepting)
        var destination by mutableStateOf(oldKey)
        val screen = OahuComposeScreen(ui.activity, {}) { BasicText(rememberSaveable { "mount draft" }) }
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        ui.setContent {
            CompositionLocalProvider(LocalSaveableStateRegistry provides parent) {
                Column {
                    rememberSaveableStateHolder().SaveableStateProvider(destination) {
                        BasicText(rememberSaveable { "holder draft" })
                    }
                    OahuMount(id, destination)
                }
            }
        }
        ui.onNodeWithText("mount draft").assertExists()
        ui.runOnIdle {
            destination = "detail"
            parent = refusesUuids
        }
        ui.onNodeWithText("holder draft").assertExists()
        ui.onNodeWithText("mount draft").assertExists()
        ui.runOnIdle {
            // The holder and the mount each save a populated map under the new parent.
            val maps = refusesUuids.performSave().values.flatten().filter { it is Map<*, *> && it.isNotEmpty() }
            assertEquals(2, maps.size)
            screen.close()
        }
    }

    @Test
    fun aValueTheParentCannotSaveFailsTheSaveAsItDoesOutsideAMount() {
        class Unsaveable
        val canBeSaved = { value: Any ->
            value !is Unsaveable && !(value is MutableState<*> && value.value is Unsaveable)
        }
        val body: @Composable (String) -> Unit = { label ->
            var held by rememberSaveable { mutableStateOf<Any?>(null) }
            BasicText(
                if (held == null) "$label empty" else "$label held",
                Modifier.clickable { held = if (held == null) Unsaveable() else null },
            )
        }
        val outside = SaveableStateRegistry(null, canBeSaved)
        val mounted = SaveableStateRegistry(null, canBeSaved)
        val screen = OahuComposeScreen(ui.activity, {}) { body("mounted") }
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        ui.setContent {
            Column {
                CompositionLocalProvider(LocalSaveableStateRegistry provides outside) { body("outside") }
                CompositionLocalProvider(LocalSaveableStateRegistry provides mounted) { OahuMount(id, "detail") }
            }
        }
        ui.onNodeWithText("outside empty").performClick()
        ui.onNodeWithText("mounted empty").performClick()
        ui.onNodeWithText("outside held").assertExists()
        ui.onNodeWithText("mounted held").assertExists()
        ui.runOnIdle {
            assertThrows(IllegalStateException::class.java) { outside.performSave() }
            assertThrows(IllegalStateException::class.java) { mounted.performSave() }
        }
        // A state holder also saves when its content leaves. Release the values before teardown.
        ui.onNodeWithText("outside held").performClick()
        ui.onNodeWithText("mounted held").performClick()
        ui.onNodeWithText("mounted empty").assertExists()
        ui.runOnIdle { screen.close() }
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

    @Test
    fun anInPlaceReplacementDrawsEveryFrameAndKeepsTheDestinationsState() {
        val original = counter("original")
        val replacement = counter("replacement")
        val originalId = ui.runOnIdle { OahuMounts.register(original) }
        var id by mutableLongStateOf(originalId)
        // Compose the mount at the same position after recreation.
        fun showCurrent() {
            val root = ComposeView(ui.activity)
            root.id = android.R.id.text1
            root.setContent { OahuMount(id, "detail-1") }
            ui.activity.setContentView(root)
        }
        ui.runOnIdle { showCurrent() }
        ui.onNodeWithText("original 0").performClick()
        ui.onNodeWithText("original 1").assertExists()

        // Step one frame at a time. Each frame draws the outgoing or the incoming screen.
        fun swapTo(next: Long, from: String, to: String) {
            ui.mainClock.autoAdvance = false
            try {
                ui.runOnUiThread { id = next }
                var arrived = false
                repeat(4) {
                    ui.mainClock.advanceTimeByFrame()
                    val shown = listOf(from, to).filter { label ->
                        ui.onAllNodesWithText(label).fetchSemanticsNodes().isNotEmpty()
                    }
                    assertEquals("frame ${it + 1} of $from to $to", 1, shown.size)
                    if (arrived) assertEquals(to, shown.single())
                    arrived = shown.single() == to
                }
                assertTrue(arrived)
            } finally {
                ui.mainClock.autoAdvance = true
            }
        }
        val replacementId = ui.runOnIdle { OahuMounts.register(replacement) }
        swapTo(replacementId, "original 1", "replacement 1")
        ui.onNodeWithText("replacement 1").performClick()
        swapTo(originalId, "replacement 2", "original 2")
        swapTo(replacementId, "original 2", "replacement 2")

        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            original.close()
            replacement.close()
            counter("restored").also {
                id = OahuMounts.register(it)
                showCurrent()
            }
        }
        ui.onNodeWithText("restored 2").assertExists()
        ui.onAllNodes(hasText("original", substring = true)).assertCountEquals(0)
        ui.runOnIdle { restored.close() }
    }

    // A screen that keeps a draft in the AndroidX saved-state registry its composition provides.
    private fun draft(label: String) = OahuComposeScreen(ui.activity, {}) {
        val registry = LocalSavedStateRegistryOwner.current.savedStateRegistry
        var value by remember {
            mutableStateOf(registry.consumeRestoredStateForKey("draft")?.getString("value") ?: "initial")
        }
        DisposableEffect(registry) {
            registry.registerSavedStateProvider("draft") { Bundle().apply { putString("value", value) } }
            onDispose { registry.unregisterSavedStateProvider("draft") }
        }
        BasicText("$label $value", Modifier.clickable { value = "edited" })
    }

    @Test
    fun anInPlaceReplacementTakesOverTheOutgoingScreensSavedStateRegistry() {
        val original = draft("original")
        val replacement = draft("replacement")
        var id by mutableLongStateOf(ui.runOnIdle { OahuMounts.register(original) })
        // Compose the mount at the same position after recreation.
        fun showCurrent() {
            val root = ComposeView(ui.activity)
            root.id = android.R.id.text1
            root.setContent { OahuMount(id, "detail-1") }
            ui.activity.setContentView(root)
        }
        ui.runOnIdle { showCurrent() }
        ui.onNodeWithText("original initial").performClick()
        ui.onNodeWithText("original edited").assertExists()
        ui.runOnIdle { id = OahuMounts.register(replacement) }
        ui.onNodeWithText("replacement edited").assertExists()

        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            original.close()
            replacement.close()
            draft("restored").also {
                id = OahuMounts.register(it)
                showCurrent()
            }
        }
        ui.onNodeWithText("restored edited").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun aScreenWithNothingToSaveSavesNoMapUnderAParentThatRefusesEmptyMaps() {
        val parent = SaveableStateRegistry(null) { !(it is Map<*, *> && it.isEmpty()) }
        val screen = OahuComposeScreen(ui.activity, {}) { BasicText("plain") }
        mountUnder(parent, ui.runOnIdle { OahuMounts.register(screen) }, "detail")
        ui.onNodeWithText("plain").assertExists()
        ui.runOnIdle {
            // A state holder with nothing to save saves no map at all.
            assertTrue(parent.performSave().values.flatten().none { it is Map<*, *> })
            screen.close()
        }
    }

    @Test
    fun aMountSavesUnderAParentThatAcceptsOnlyStringsAndTheMapsAStateHolderSaves() {
        val parent = SaveableStateRegistry(null) { value ->
            value is String || (value is Map<*, *> && value.values.all { it is Map<*, *> })
        }
        val screen = OahuComposeScreen(ui.activity, {}) { BasicText(rememberSaveable { "draft" }) }
        mountUnder(parent, ui.runOnIdle { OahuMounts.register(screen) }, "detail")
        ui.onNodeWithText("draft").assertExists()
        ui.runOnIdle {
            assertTrue(parent.performSave().values.flatten().any { it is Map<*, *> && it.isNotEmpty() })
            screen.close()
        }
    }

    @Test
    fun aMountsSavedStateOwnerIsInTheLifecycleStateAStateHoldersOwnerIsIn() {
        lateinit var mountOwner: SavedStateRegistryOwner
        lateinit var holderOwner: SavedStateRegistryOwner
        val screen = OahuComposeScreen(ui.activity, {}) {
            val owner = LocalSavedStateRegistryOwner.current
            SideEffect { mountOwner = owner }
        }
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        ui.setContent {
            Column {
                rememberSaveableStateHolder().SaveableStateProvider("detail") {
                    val owner = LocalSavedStateRegistryOwner.current
                    SideEffect { holderOwner = owner }
                }
                OahuMount(id, "detail")
            }
        }
        ui.runOnIdle {
            assertNotSame(holderOwner, mountOwner)
            assertEquals(Lifecycle.State.INITIALIZED, holderOwner.lifecycle.currentState)
            assertEquals(Lifecycle.State.INITIALIZED, mountOwner.lifecycle.currentState)
            screen.close()
        }
    }

    // Edit a counter, replace it in place with screens that keep no saveable state, recreate the
    // activity, and mount a counter again under the same destination.
    private fun checkEditSurvivesReplacementsThatDoNotConsumeIt(loadingScreens: Int) {
        val edited = counter("edited")
        val loading = List(loadingScreens) { OahuComposeScreen(ui.activity, {}) { BasicText("loading $it") } }
        var id by mutableLongStateOf(ui.runOnIdle { OahuMounts.register(edited) })
        // Compose the mount at the same position after recreation.
        fun showCurrent() {
            val root = ComposeView(ui.activity)
            root.id = android.R.id.text1
            root.setContent { OahuMount(id, "detail-1") }
            ui.activity.setContentView(root)
        }
        ui.runOnIdle { showCurrent() }
        ui.onNodeWithText("edited 0").performClick()
        ui.onNodeWithText("edited 1").assertExists()
        loading.forEachIndexed { index, screen ->
            ui.runOnIdle { id = OahuMounts.register(screen) }
            ui.onNodeWithText("loading $index").assertExists()
        }

        ui.activityRule.scenario.recreate()
        val again = ui.runOnIdle {
            edited.close()
            loading.forEach { it.close() }
            counter("again").also {
                id = OahuMounts.register(it)
                showCurrent()
            }
        }
        ui.onNodeWithText("again 1").assertExists()
        ui.runOnIdle { again.close() }
    }

    @Test
    fun anEditSurvivesRecreationBehindAReplacementThatDoesNotConsumeIt() {
        checkEditSurvivesReplacementsThatDoNotConsumeIt(loadingScreens = 1)
    }

    @Test
    fun anEditSurvivesRecreationBehindTwoReplacementsThatDoNotConsumeIt() {
        checkEditSurvivesReplacementsThatDoNotConsumeIt(loadingScreens = 2)
    }

    // Two values under one saveable key: the loop's iterations share a composite key hash. With
    // saveNothing, the screen consumes one value and its provider saves nothing.
    private fun pair(label: String, saveNothing: Boolean = false) = OahuComposeScreen(ui.activity, {}) {
        repeat(if (saveNothing) 1 else 2) { index ->
            val value = rememberSaveable(saver = if (saveNothing) SavesNothing else autoSaver()) { "$label $index" }
            BasicText(value)
        }
    }

    @Test
    fun aValueLeftUnderAKeyWhoseProviderSavesNothingSurvivesRecreation() {
        val first = pair("first")
        val nothing = pair("nothing", saveNothing = true)
        var id by mutableLongStateOf(ui.runOnIdle { OahuMounts.register(first) })
        // Compose the mount at the same position after recreation.
        fun showCurrent() {
            val root = ComposeView(ui.activity)
            root.id = android.R.id.text1
            root.setContent { OahuMount(id, "detail-1") }
            ui.activity.setContentView(root)
        }
        ui.runOnIdle { showCurrent() }
        ui.onNodeWithText("first 1").assertExists()
        ui.runOnIdle { id = OahuMounts.register(nothing) }
        ui.onNodeWithText("first 0").assertExists()

        ui.activityRule.scenario.recreate()
        val third = ui.runOnIdle {
            first.close()
            nothing.close()
            pair("third").also {
                id = OahuMounts.register(it)
                showCurrent()
            }
        }
        ui.onNodeWithText("first 1").assertExists()
        ui.onNodeWithText("third 1").assertExists()
        ui.runOnIdle { third.close() }
    }

    @Test
    fun aMountedScreenCanUnregisterASaveableEntryTwice() {
        var registry: SaveableStateRegistry? = null
        val screen = OahuComposeScreen(ui.activity, {}) {
            registry = LocalSaveableStateRegistry.current
            BasicText("screen")
        }
        mountUnder(SaveableStateRegistry(null) { true }, ui.runOnIdle { OahuMounts.register(screen) }, "detail")
        ui.onNodeWithText("screen").assertExists()
        ui.runOnIdle {
            val mounted = checkNotNull(registry)
            val first = mounted.registerProvider("draft") { "first" }
            val second = mounted.registerProvider("draft") { "second" }
            first.unregister()
            first.unregister()
            assertEquals(mapOf("draft" to listOf("second")), mounted.performSave().filterKeys { it == "draft" })
            second.unregister()
            assertTrue("draft" !in mounted.performSave())
            screen.close()
        }
    }

    // A screen with a provider that stays registered for the life of its registry. It records when
    // the provider is saved and when the screen's effect ends.
    private fun recorded(label: String, events: MutableList<String>) = OahuComposeScreen(ui.activity, {}) {
        val registry = checkNotNull(LocalSaveableStateRegistry.current)
        remember(registry) {
            registry.registerProvider("probe") {
                events += "save $label"
                label
            }
        }
        DisposableEffect(Unit) { onDispose { events += "dispose $label" } }
        BasicText(label)
    }

    @Test
    fun anInPlaceReplacementSavesTheOutgoingScreenOnceBeforeItsEffectsEnd() {
        val events = mutableListOf<String>()
        val original = recorded("original", events)
        val replacement = recorded("replacement", events)
        var id by mutableLongStateOf(ui.runOnIdle { OahuMounts.register(original) })
        ui.setContent { OahuMount(id, "detail-1") }
        ui.onNodeWithText("original").assertExists()
        ui.runOnIdle { id = OahuMounts.register(replacement) }
        ui.onNodeWithText("replacement").assertExists()
        ui.runOnIdle {
            assertEquals(listOf("save original", "dispose original"), events)
            original.close()
            replacement.close()
        }
    }

    @Test
    fun aMountThatLeavesSavesItsScreenBeforeTheScreensEffectsEnd() {
        val events = mutableListOf<String>()
        val screen = recorded("screen", events)
        val id = ui.runOnIdle { OahuMounts.register(screen) }
        var shown by mutableStateOf(true)
        ui.setContent {
            val backStack = rememberSaveableStateHolder()
            if (shown) backStack.SaveableStateProvider("entry") { OahuMount(id, "detail-1") }
        }
        ui.onNodeWithText("screen").assertExists()
        ui.runOnIdle { shown = false }
        ui.onNodeWithText("screen").assertDoesNotExist()
        ui.runOnIdle {
            assertEquals("dispose screen", events.last())
            assertTrue(events.dropLast(1).isNotEmpty() && events.dropLast(1).all { it == "save screen" })
            screen.close()
        }
    }
}

private val SavesNothing = Saver<String, String>(save = { null }, restore = { it })
