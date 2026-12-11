package com.adamessenmacher.oahu.compose.abi

import android.view.View

/** One native screen. The host reads its view for a container or registers it for a mount. */
public interface OahuScreenHandle {
    /**
     * Set a distinct, stable view ID before attaching each placement that uses saved state.
     * To retain remembered state and effects across a detach, keep the activity content root that owns
     * the window recomposer attached. Remove and re-add this view beneath that root, in the same
     * window under the same view-tree saved-state owner.
     */
    public val view: View

    /** Ends this presentation once. A nested or later close leaves cleanup to the first call, even if it threw. */
    public fun close()
}
