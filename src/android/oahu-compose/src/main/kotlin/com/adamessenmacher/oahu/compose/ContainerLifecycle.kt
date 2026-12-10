package com.adamessenmacher.oahu.compose

import android.view.View
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.findViewTreeLifecycleOwner
import androidx.lifecycle.setViewTreeLifecycleOwner

/** Follow the current host while attached. Only closing the screen destroys the container lifecycle. */
internal class ContainerLifecycle(private val view: View) : LifecycleOwner, View.OnAttachStateChangeListener {
    override val lifecycle = LifecycleRegistry(this)
    private var parentLifecycle: Lifecycle? = null
    private var closed = false
    private val observer = LifecycleEventObserver { _, _ -> syncState() }

    init {
        lifecycle.currentState = Lifecycle.State.CREATED
        view.setViewTreeLifecycleOwner(this)
        view.addOnAttachStateChangeListener(this)
    }

    override fun onViewAttachedToWindow(v: View) =
        observe((v.parent as? View)?.findViewTreeLifecycleOwner()?.lifecycle)

    override fun onViewDetachedFromWindow(v: View) = observe(null)

    private fun observe(parent: Lifecycle?) {
        if (closed) return
        parentLifecycle?.removeObserver(observer)
        parentLifecycle = parent
        parent?.addObserver(observer)
        syncState()
    }

    private fun syncState() {
        // Adding the parent observer can synchronously start and close this screen.
        if (closed) return
        val state = parentLifecycle?.currentState ?: Lifecycle.State.CREATED
        lifecycle.currentState = maxOf(state, Lifecycle.State.CREATED)
    }

    fun close() {
        if (closed) return
        closed = true
        view.removeOnAttachStateChangeListener(this)
        parentLifecycle?.removeObserver(observer)
        parentLifecycle = null
        lifecycle.currentState = Lifecycle.State.DESTROYED
    }
}
