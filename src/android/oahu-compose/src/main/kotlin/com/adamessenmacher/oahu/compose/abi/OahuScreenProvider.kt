package com.adamessenmacher.oahu.compose.abi

import android.content.Context
import com.adamessenmacher.oahu.abi.OahuPort

/**
 * One contract's screen factory. Generated: a public final class with a public no-argument constructor, which holds
 * no state. The Android host finds it by name and calls both members on the Android UI thread only.
 */
public interface OahuScreenProvider {
    /**
     * The contract hash this provider was generated for: the unsigned 64-bit hash, as the same 64 bits. A constant,
     * which the host reads once per provider instance.
     */
    public val contractHash: Long

    /**
     * Connects a model to [port] and returns its screen. Called once per screen, on the Android UI thread, after the
     * host has compared [contractHash] with the exporter's, so a mismatch never reaches this call. [context] is the
     * one the screen's view would be built with: the activity for a container, the application context for a mount.
     *
     * A stream that replays nothing at subscribe is a fault, reported through the port. If connecting the model
     * throws, for any kind of stream, the connection has already closed and attempted to detach the streams it
     * opened, and the exception leaves this call. A stream whose detach failed can stay attached, with the detach failure suppressed
     * on that exception, so the caller, which still owns the exporter, disposes it, and that ends whatever stayed
     * attached. If building the handle throws after the model connected, the provider closes the model and then
     * rethrows that failure; if closing the model throws too, its exception is added to the failure as suppressed.
     * A fault while the model subscribes, such as bytes that do not decode, is the connection's: it reports it
     * through [OahuPort.reportFault]. The provider keeps neither the port nor the context.
     */
    public fun createScreen(context: Context, port: OahuPort): OahuScreenHandle
}
