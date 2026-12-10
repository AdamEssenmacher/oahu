package com.adamessenmacher.oahu.abi

import android.view.View

/** One native screen. The host reads its view for a container or registers it for a mount. */
public interface OahuScreenHandle {
    /**
     * Set a distinct, stable view ID before attaching each placement that uses saved state.
     * After a temporary detach, reattach under the same view-tree saved-state owner in the same window.
     */
    public val view: View

    /** Ends this presentation once. A nested or later close leaves cleanup to the first call, even if it threw. */
    public fun close()
}
