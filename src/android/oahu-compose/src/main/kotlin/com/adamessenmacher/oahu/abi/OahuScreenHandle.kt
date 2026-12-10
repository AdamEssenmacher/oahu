package com.adamessenmacher.oahu.abi

import android.view.View

/** One native screen. The host reads its view for a container or registers it for a mount. */
public interface OahuScreenHandle {
    public val view: View
    public fun close()
}
