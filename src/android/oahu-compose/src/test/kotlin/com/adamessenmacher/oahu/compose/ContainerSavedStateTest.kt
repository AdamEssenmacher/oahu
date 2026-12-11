package com.adamessenmacher.oahu.compose

import android.widget.FrameLayout
import androidx.activity.ComponentActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [28, 36])
class ContainerSavedStateTest {
    @get:Rule val ui = createAndroidComposeRule<ComponentActivity>()

    private fun host() = FrameLayout(ui.activity).also { ui.activity.setContentView(it) }

    private fun counter(label: String, initial: Int, id: Int) =
        OahuComposeScreen(ui.activity, {}) {
            var value by rememberSaveable { mutableIntStateOf(initial) }
            BasicText("$label $value", Modifier.clickable { value++ })
        }.also { it.view.id = id }

    @Test
    fun siblingsRestoreByPlacementWhenRecreatedInReverseOrder() {
        val firstId = android.R.id.text1
        val secondId = android.R.id.text2
        val original = ui.runOnIdle {
            val host = host()
            listOf(counter("first", 1, firstId), counter("second", 10, secondId))
                .onEach { host.addView(it.view) }
        }
        ui.onNodeWithText("first 1").performClick()
        ui.onNodeWithText("second 10").performClick()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            original.forEach { it.close() }
            val host = host()
            listOf(counter("second", -1, secondId), counter("first", -1, firstId))
                .onEach { host.addView(it.view) }
        }
        ui.onNodeWithText("first 2").assertExists()
        ui.onNodeWithText("second 11").assertExists()
        ui.runOnIdle { restored.forEach { it.close() } }
    }

    @Test
    fun replacementRestoresWhenPreviousRootClosesAfterTheSwap() {
        val host = ui.runOnIdle { host() }
        val first = ui.runOnIdle { counter("first", 1, android.R.id.text1).also { host.addView(it.view) } }
        ui.onNodeWithText("first 1").assertExists()
        val next = ui.runOnIdle {
            val replacement = counter("next", 10, android.R.id.text2)
            host.removeView(first.view)
            host.addView(replacement.view)
            first.close()
            replacement
        }
        ui.onNodeWithText("next 10").performClick()
        ui.onNodeWithText("next 11").assertExists()
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            next.close()
            counter("next", -1, android.R.id.text2).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { restored.close() }
    }

    @Test
    fun replacementUnderTheSameIdRestoresAfterAThrowingDisposal() {
        val failure = IllegalStateException("dispose")
        val later = IllegalStateException("model")
        var closes = 0
        replaceUnderTheSameId(
            disposal = { throw failure },
            onClose = { closes++; throw later },
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
                assertTrue(failure.suppressed.contains(later))
                assertEquals(1, closes)
            },
        )
        assertEquals(1, closes)
    }

    @Test
    fun replacementUnderTheSameIdRestoresAfterACleanClose() {
        var disposals = 0
        replaceUnderTheSameId(disposal = { disposals++ }, closeFirst = { it.close() })
        assertEquals(1, disposals)
    }

    @Test
    fun replacementUnderTheSameIdRestoresWhenTheModelCloseThrowsAfterACleanDisposal() {
        val failure = IllegalStateException("model")
        var disposals = 0
        replaceUnderTheSameId(
            disposal = { disposals++ },
            onClose = { throw failure },
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            },
        )
        assertEquals(1, disposals)
    }

    @Test
    fun closingAFailedContainerAgainLeavesTheReplacementRegistered() {
        val failure = IllegalStateException("dispose")
        var closes = 0
        replaceUnderTheSameId(
            disposal = { throw failure },
            onClose = { closes++ },
            closeFirst = { first ->
                assertSame(failure, assertThrows(IllegalStateException::class.java) { first.close() })
            },
            afterReplacement = { first -> first.close() },
        )
        assertEquals(1, closes)
    }

    private fun replaceUnderTheSameId(
        disposal: () -> Unit,
        onClose: () -> Unit = {},
        closeFirst: (OahuComposeScreen) -> Unit,
        afterReplacement: (OahuComposeScreen) -> Unit = {},
    ) {
        val id = android.R.id.text1
        val host = ui.runOnIdle { host() }
        val first = ui.runOnIdle {
            OahuComposeScreen(ui.activity, onClose) {
                var value by rememberSaveable { mutableIntStateOf(1) }
                DisposableEffect(Unit) { onDispose(disposal) }
                BasicText("first $value", Modifier.clickable { value++ })
            }
        }
        val firstView = ui.runOnIdle { first.view.also { it.id = id; host.addView(it) } }
        ui.onNodeWithText("first 1").assertExists()
        val next = ui.runOnIdle {
            closeFirst(first)
            host.removeView(firstView)
            counter("next", 10, id).also { host.addView(it.view) }
        }
        ui.onNodeWithText("next 10").performClick()
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { afterReplacement(first) }
        ui.activityRule.scenario.recreate()
        val restored = ui.runOnIdle {
            next.close()
            counter("next", -1, id).also { ui.activity.setContentView(it.view) }
        }
        ui.onNodeWithText("next 11").assertExists()
        ui.runOnIdle { restored.close() }
    }
}
