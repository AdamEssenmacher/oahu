package probe

import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.Parcel
import android.util.Log
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.Color
import androidx.lifecycle.lifecycleScope
import androidx.navigationevent.NavigationEventTransitionState
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import androidx.navigation3.runtime.NavEntry
import androidx.navigation3.runtime.rememberSaveableStateHolderNavEntryDecorator
import androidx.navigation3.ui.NavDisplay
import com.adamessenmacher.oahu.compose.OahuComposeScreen
import com.adamessenmacher.oahu.compose.OahuMount
import com.adamessenmacher.oahu.compose.abi.OahuMounts

private fun trace(message: String) = Log.i("OahuNavProbe", message)
private data class Input(val revision: Long, val path: List<String>, val guarded: Boolean = false)

class ProbeActivity : ComponentActivity() {
    private var state by mutableStateOf(Input(0, emptyList()))
    private var standalone = false
    private var captureId = false
    private var deferReplacement = false
    private var pending: Input? = null
    private var exercise = ""
    private val visits = mutableMapOf<String, Slot>()

    private inner class Slot(initial: Visit) {
        var current by mutableStateOf(initial)
    }

    private inner class Visit(val key: String) {
        var edit: (() -> Unit)? = null
        var closed by mutableStateOf(false)
        var drewAfterClose = false
        var draws = 0
        val handle = OahuComposeScreen(this@ProbeActivity, {
            check(!closed)
            closed = true
            trace("close $key")
        }) { Screen() }
        val id = OahuMounts.register(handle)

        @Composable
        fun Screen() {
            var value by rememberSaveable { mutableStateOf("blank") }
            DisposableEffect(Unit) {
                trace("enter $key $id $value")
                edit = { value = "probe-payload-$key" }
                onDispose {
                    edit = null
                    trace("dispose $key $id draws=$draws drewAfterClose=$drewAfterClose")
                }
            }
            SideEffect { trace("render $key $value") }
            val color = if (key == "b") Color.Yellow else Color.Cyan
            Box(Modifier.fillMaxSize().background(color).drawWithContent {
                drawContent()
                draws++
                if (closed && !drewAfterClose) {
                    drewAfterClose = true
                    trace("draw-after-close $key")
                }
            }, contentAlignment = Alignment.Center) {
                BasicText("Visit $key / $value")
            }
        }

        fun retire() {
            if (closed) return
            OahuMounts.unregister(id)
            handle.close()
        }
    }

    private fun submit(path: List<String>, guard: Boolean = false) {
        val input = Input((pending ?: state).revision + 1, path, guard)
        val transition = navigationEventDispatcher.transitionState
        if (deferReplacement && (pending != null || transition.value is NavigationEventTransitionState.InProgress)) {
            trace("queue $input")
            if (intent.getBooleanExtra("releaseOnQueue", false)) {
                // Existing placements can draw until disposal. New placements need a live registration.
                visits.filterKeys { it !in path }.values.forEach { it.current.retire() }
            }
            if (pending == null) {
                lifecycleScope.launch {
                    transition.first { it is NavigationEventTransitionState.Idle }
                    // Keep the old path until the completion callback has returned, even if Idle came first.
                    Handler(Looper.getMainLooper()).post {
                        if (isDestroyed) return@post
                        when (exercise) {
                            "detach" -> {
                                trace("detach before drain")
                                recreate()
                                delayDrain()
                            }
                            "secondBack" -> {
                                trace("second Back before drain")
                                onBackPressedDispatcher.onBackPressed()
                                drain()
                            }
                            else -> drain()
                        }
                    }
                }
            }
            pending = input
            return
        }
        applyInput(input)
    }

    private fun delayDrain() {
        // Intentionally leave this callback outstanding across recreation to test the attachment check.
        Handler(Looper.getMainLooper()).postDelayed({ drain() }, 600)
    }

    private fun drain() {
        if (isDestroyed || isChangingConfigurations) {
            trace("discard detached drain")
            return
        }
        val target = checkNotNull(pending)
        pending = null
        exercise = ""
        applyInput(target)
    }

    private fun applyInput(input: Input) {
        val path = input.path
        val retired = visits.filterKeys { it !in path }
        retired.keys.forEach { visits.remove(it) }
        path.forEach { key ->
            val slot = visits.getOrPut(key) { Slot(Visit(key)) }
            if (slot.current.closed) {
                val retiredId = slot.current.id
                if (intent.getBooleanExtra("stale", false)) {
                    trace("stale $key $retiredId")
                } else {
                    slot.current = Visit(key)
                    trace("renew $key $retiredId -> ${slot.current.id}")
                }
            }
        }
        state = input
        trace("submit $state")
        retired.values.forEach { it.current.retire() }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        standalone = savedInstanceState?.getBoolean("standalone") ?: intent.getBooleanExtra("standalone", false)
        deferReplacement = intent.getBooleanExtra("defer", false)
        captureId = intent.getBooleanExtra("captureId", false)
        val path = savedInstanceState?.getStringArrayList("path") ?: listOf("a")
        trace("create standalone=$standalone defer=$deferReplacement captureId=$captureId restored=${savedInstanceState != null}")
        state = Input(savedInstanceState?.getLong("revision") ?: 0, emptyList())
        submit(path, savedInstanceState?.getBoolean("guard") ?: false)
        setContent {
            val input = state
            SideEffect { trace("applied $input") }
            if (standalone) {
                OahuMount(visits.getValue("a").current.id, destinationKey = "a")
            } else {
                NavDisplay(
                    backStack = input.path,
                    entryDecorators = listOf(rememberSaveableStateHolderNavEntryDecorator()),
                    onBack = {
                        trace("request rev=${input.revision} owner=${(pending ?: state).revision} guarded=${input.guarded}")
                        if (!input.guarded && pending == null && input == state && input.path.size > 1) {
                            submit(input.path.dropLast(1))
                        }
                        trace("return rev=${state.revision}")
                    },
                    entryProvider = { key ->
                        // Hold the slot through the exit. A fresh lookup could fail after removal.
                        val slot = visits.getValue(key)
                        val captured = slot.current.id
                        NavEntry(key, contentKey = key) {
                            val id = if (captureId) captured else slot.current.id
                            SideEffect { trace("place $key $id") }
                            OahuMount(id, destinationKey = key)
                        }
                    },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        val command = intent.getStringExtra("command") ?: return
        trace("command $command")
        when (command) {
            "edit" -> checkNotNull(visits.getValue(state.path.last()).current.edit).invoke()
            "guard" -> submit(state.path, !state.guarded)
            "swap" -> {
                val slot = visits.getValue(state.path.last())
                val old = slot.current
                slot.current = Visit(old.key)
                trace("swap ${old.id} -> ${slot.current.id}")
                submit(state.path)
                old.retire()
            }
            "recreate" -> recreate()
            "reassert" -> submit(state.path)
            "repeat", "guardRepeat", "secondBack", "detach" -> {
                exercise = command
                lifecycleScope.launch {
                    navigationEventDispatcher.transitionState.first {
                        it is NavigationEventTransitionState.InProgress
                    }
                    delay(220)
                    submit(listOf("a", "x", "y"))
                    delay(160)
                    submit(listOf("a", "b", "y"), guard = command == "guardRepeat")
                }
            }
            "replaceLater" -> window.decorView.postDelayed({ submit(listOf("a", "x", "y")) }, 850)
            else -> {
                require(command.matches(Regex("a[bcxy]*")) && command.toSet().size == command.length)
                submit(command.map { it.toString() })
            }
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        val latest = pending ?: state
        outState.putStringArrayList("path", ArrayList(latest.path))
        outState.putLong("revision", latest.revision)
        outState.putBoolean("guard", latest.guarded)
        outState.putBoolean("standalone", standalone)
        super.onSaveInstanceState(outState)
        // Count unique edit sentinels in the activity's actual saved bundle, including nested holders.
        val parcel = Parcel.obtain()
        try {
            parcel.writeBundle(outState)
            val bytes = parcel.marshall()
            val copies = state.path.associateWith { key ->
                val token = "probe-payload-$key"
                listOf(Charsets.UTF_8, Charsets.UTF_16LE).sumOf { charset ->
                    val pattern = token.toByteArray(charset)
                    (0..bytes.size - pattern.size).count { i ->
                        pattern.indices.all { bytes[i + it] == pattern[it] }
                    }
                }
            }
            trace("saved $copies")
        } finally {
            parcel.recycle()
        }
    }

    override fun onDestroy() {
        super.onDestroy()
        visits.values.forEach { it.current.retire() }
    }
}
