// Screen providers for the .NET smoke app's test contracts. SmokeGreetingScreenProvider is written as the Kotlin
// emitter writes a model and its provider, except that its content reports what it shows; the others break on
// purpose. SmokeProbe lets the smoke app read what they did, and place a mount, by JNI name. Each hash is the first
// 8 bytes of the SHA-256 of the contract's signature, in the comment.
package com.adamessenmacher.oahu.screens

import android.app.Activity
import android.content.Context
import android.os.Looper
import android.view.View
import android.view.ViewGroup
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.platform.ComposeView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.setViewTreeLifecycleOwner
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import androidx.savedstate.setViewTreeSavedStateRegistryOwner
import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.compose.OahuComposeScreen
import com.adamessenmacher.oahu.compose.OahuMount
import com.adamessenmacher.oahu.compose.abi.OahuMounts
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
    internal var shown: String? = null
    internal var placementsComposed = 0
    private var placement: Placement? = null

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

    /** The greeting a placed greeting screen last composed, or null if none has since the last placement. */
    @JvmStatic
    public fun shown(): String? = shown

    /** How many times the current placement has composed, whether or not its ID found a screen. */
    @JvmStatic
    public fun placementsComposed(): Int = placementsComposed

    /** Draws mount [id] with OahuMount in a view added to the activity's content, replacing any earlier placement. */
    @JvmStatic
    public fun place(activity: Activity, id: Long) {
        checkUiThread()
        unplace()
        shown = null
        placementsComposed = 0
        placement = Placement(activity, id)
    }

    /** Removes the placement, if any, which ends its composition. */
    @JvmStatic
    public fun unplace() {
        checkUiThread()
        placement?.remove()
        placement = null
    }

    @JvmStatic
    public fun reset() {
        greetingModel = null
        port = null
        closes = 0
        mismatchCreates = 0
        unplace()
        shown = null
        placementsComposed = 0
    }

    /**
     * Whether the Compose library's registry resolves mount [id] now, without waiting for a placement to compose. The
     * registry's lookup is internal to that library, so it is called by reflection; the smoke app's R8 rules keep it.
     */
    @JvmStatic
    public fun resolves(id: Long): Boolean {
        checkUiThread()
        val resolve = OahuMounts::class.java.declaredMethods.single {
            it.name == "resolve" || it.name.startsWith("resolve$")
        }
        resolve.isAccessible = true
        return resolve.invoke(OahuMounts, id) != null
    }
}

// The smoke activity is a plain Activity, so the placement brings the owners a ComposeView looks for in its view tree.
private class Placement(activity: Activity, id: Long) : LifecycleOwner, SavedStateRegistryOwner {
    private val registry = LifecycleRegistry(this)
    private val controller = SavedStateRegistryController.create(this)
    override val lifecycle: Lifecycle get() = registry
    override val savedStateRegistry: SavedStateRegistry get() = controller.savedStateRegistry
    private val view: View

    init {
        controller.performRestore(null)
        registry.currentState = Lifecycle.State.RESUMED
        view = ComposeView(activity).apply {
            setViewTreeLifecycleOwner(this@Placement)
            setViewTreeSavedStateRegistryOwner(this@Placement)
            setContent {
                OahuMount(id)
                SideEffect { SmokeProbe.placementsComposed++ }
            }
        }
        activity.addContentView(view, ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
    }

    fun remove() {
        (view.parent as? ViewGroup)?.removeView(view)
        registry.currentState = Lifecycle.State.DESTROYED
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
            val screen = OahuComposeScreen(context, { SmokeProbe.closes++; model._close() }) {
                val greeting = model.greeting
                SideEffect { SmokeProbe.shown = greeting }
            }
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

// oahu 1 contract SmokeUnmountable
// stream 0 state Count: int
// A provider whose handle has no Compose content, so the registry refuses to mount it, and no view, so a container
// cannot show it. It counts its close.
public class SmokeUnmountableScreenProvider : OahuScreenProvider {
    // 0x8cda30a4d5f61353
    override val contractHash: Long get() = -8297265878954273965L

    override fun createScreen(context: Context, port: OahuPort): OahuScreenHandle {
        checkUiThread()
        return object : OahuScreenHandle {
            override val view: View get() = error("This smoke screen has no view.")

            override fun close() {
                SmokeProbe.closes++
            }
        }
    }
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
