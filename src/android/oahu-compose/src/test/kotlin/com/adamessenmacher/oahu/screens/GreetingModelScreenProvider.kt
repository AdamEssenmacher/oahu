// Written as the Kotlin emitter writes a model and its provider, for a contract with one state, Greeting: string (0).
@file:OptIn(OahuGeneratedApi::class)

package com.adamessenmacher.oahu.screens

import android.content.Context
import android.os.Looper
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.mutableStateOf
import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.compose.OahuComposeScreen
import com.adamessenmacher.oahu.compose.abi.OahuScreenHandle
import com.adamessenmacher.oahu.compose.abi.OahuScreenProvider
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuReader

// A stream that fails to open closes the connection, which detaches the streams already open, so the model adds no
// cleanup of its own.
public class GreetingModel(port: OahuPort) {
    private val _connection = OahuConnection(port)
    private val _greeting: MutableState<String> = run {
        var state: MutableState<String>? = null
        _connection.openSubscription(
            0,
            OahuReader::readString,
            { value -> value.also { if (state == null) state = mutableStateOf(it) } },
            requiresReplay = true,
        ) { value, _ -> checkNotNull(state).value = value }
        checkNotNull(state)
    }

    public val greeting: String get() = _greeting.value

    public fun _close() {
        _connection.close()
    }
}

// The app's hand-written screen, found by its name.
@Composable
public fun GreetingModelScreen(model: GreetingModel) {
    BasicText(model.greeting)
}

public class GreetingModelScreenProvider : OahuScreenProvider {
    // 0x8000000000000000, the one hash with no Long literal.
    override val contractHash: Long get() = Long.MIN_VALUE

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle =
        connectGreetingScreen(port) { model -> OahuComposeScreen(context, model::_close) { GreetingModelScreen(model) } }
}

// What createScreen does, with the handle's construction passed in so a test can make it fail.
internal fun connectGreetingScreen(port: OahuPort, present: (GreetingModel) -> OahuScreenHandle): OahuScreenHandle {
    check(Looper.myLooper() === Looper.getMainLooper()) { "Create a screen on the Android UI thread." }
    val model = GreetingModel(port)
    try {
        return present(model)
    } catch (failure: Throwable) {
        // The build failure is what the caller sees. A failure to close the model travels with it.
        try {
            model._close()
        } catch (cleanup: Throwable) {
            if (cleanup !== failure) failure.addSuppressed(cleanup)
        }
        throw failure
    }
}
