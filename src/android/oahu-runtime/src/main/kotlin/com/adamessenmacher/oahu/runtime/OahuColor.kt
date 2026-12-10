package com.adamessenmacher.oahu.runtime

/** Straight sRGB components. A transparent color still carries all three color channels. */
internal data class OahuColor(val red: Int, val green: Int, val blue: Int, val alpha: Int = 255) {
    init {
        require(red in 0..255 && green in 0..255 && blue in 0..255 && alpha in 0..255) {
            "Each color component must be between 0 and 255."
        }
    }
}
