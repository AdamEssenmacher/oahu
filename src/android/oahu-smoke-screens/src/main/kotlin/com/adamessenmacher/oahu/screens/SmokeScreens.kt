// Screen providers for the .NET smoke app's test contracts. SmokeGreetingScreenProvider is written as the Kotlin
// emitter writes a model and its provider; the others break on purpose. SmokeProbe lets the smoke app read what
// they did, by JNI name. Each hash is the first 8 bytes of the SHA-256 of the contract's signature, in the comment.
package com.adamessenmacher.oahu.screens

import android.content.Context
import android.os.Looper
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.mutableStateOf
import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.compose.OahuComposeScreen
import com.adamessenmacher.oahu.compose.abi.OahuScreenHandle
import com.adamessenmacher.oahu.compose.abi.OahuScreenProvider
import com.adamessenmacher.oahu.runtime.OahuConnection
import com.adamessenmacher.oahu.runtime.OahuReader

/** What the providers did, for the smoke app. UI thread only. */
public object SmokeProbe {
    internal var greetingModel: SmokeGreetingModel? = null
    internal var port: OahuPort? = null
    internal var closes = 0
    internal var mismatchCreates = 0

    /** The greeting of the last screen created, or null if none was. */
    @JvmStatic
    public fun greeting(): String? = greetingModel?.greeting

    /** Calls the last screen's method Hold. */
    @JvmStatic
    public fun hold() {
        checkNotNull(greetingModel).hold()
    }

    /** How many times a greeting screen closed its model. */
    @JvmStatic
    public fun closes(): Int = closes

    /** How many times the mismatched provider was asked for a screen. */
    @JvmStatic
    public fun mismatchCreates(): Int = mismatchCreates

    /** The port the last provider was given, held strongly so that the smoke app can check its managed peer. */
    @JvmStatic
    public fun port(): OahuPort? = port

    @JvmStatic
    public fun reset() {
        greetingModel = null
        port = null
        closes = 0
        mismatchCreates = 0
    }
}

private fun checkUiThread() = check(Looper.myLooper() === Looper.getMainLooper()) { "Create a screen on the Android UI thread." }

// oahu 1 contract SmokeGreeting
// stream 0 state Greeting: string
// member 0 method Hold()
public class SmokeGreetingModel(port: OahuPort) {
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

    public fun hold() {
        _connection.call(0)
    }

    public fun _close() {
        _connection.close()
    }
}

public class SmokeGreetingScreenProvider : OahuScreenProvider {
    // 0xe0f6c9de20263b99
    override val contractHash: Long get() = -2236378209083573351L

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle {
        checkUiThread()
        val model = SmokeGreetingModel(port)
        try {
            val screen = OahuComposeScreen(context, { SmokeProbe.closes++; model._close() }) { }
            SmokeProbe.greetingModel = model
            SmokeProbe.port = port
            return screen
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
}

// oahu 1 contract SmokeMismatch
// stream 0 state Count: int
// The contract's hash is 0x5cf7426d4513cefa. This provider has another, so the host never asks it for a screen.
public class SmokeMismatchScreenProvider : OahuScreenProvider {
    override val contractHash: Long get() = 0x0123456789abcdefL

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle {
        SmokeProbe.mismatchCreates++
        error("The host asked a provider whose hash differs for a screen.")
    }
}

// oahu 1 contract SmokeThrowing
// stream 0 state Count: int
// A provider that throws after it subscribed, and leaves its stream open, against the rule that it closes the model
// first. So only the host's disposal of the exporter can end the subscription the smoke app watches.
public class SmokeThrowingScreenProvider : OahuScreenProvider {
    // 0x7a9a87fd929719ee
    override val contractHash: Long get() = 8834523142196500974L

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle {
        checkUiThread()
        SmokeProbe.port = port
        OahuConnection(port).openSubscription(0, OahuReader::readInt, { it }, requiresReplay = true) { _, _ -> }
        throw IllegalStateException("The smoke provider failed on purpose.")
    }
}

// oahu 1 contract SmokeUnconstructed
// stream 0 state Count: int
// A class of the provider's name that the host cannot create: it has no public no-argument constructor.
public class SmokeUnconstructedScreenProvider private constructor(private val hash: Long) : OahuScreenProvider {
    override val contractHash: Long get() = hash

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle =
        error("The host created a provider with no public no-argument constructor.")
}

// oahu 1 contract SmokeConstructorThrows
// stream 0 state Count: int
// A provider whose public no-argument constructor throws, so the host never has one to read a hash from.
public class SmokeConstructorThrowsScreenProvider : OahuScreenProvider {
    init {
        refuse()
    }

    override val contractHash: Long get() = error("The host read the hash of a provider whose constructor threw.")

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle =
        error("The host asked a provider whose constructor threw for a screen.")

    private fun refuse(): Unit = throw IllegalStateException("The smoke provider's constructor failed on purpose.")
}

// oahu 1 contract SmokeStaticInitFails
// stream 0 state Count: int
// A provider whose static initialization throws, the first time the host creates one. The JVM then reports only that
// the class could not be initialized, so the host must keep the first cause.
public class SmokeStaticInitFailsScreenProvider : OahuScreenProvider {
    private companion object {
        init {
            failStaticInitialization()
        }
    }

    override val contractHash: Long get() = error("The host read the hash of a provider whose class failed to initialize.")

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle =
        error("The host asked a provider whose class failed to initialize for a screen.")
}

private fun failStaticInitialization(): Unit =
    throw IllegalStateException("The smoke provider's static initialization failed on purpose.")
