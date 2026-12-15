package com.adamessenmacher.oahu.compose

import androidx.compose.ui.graphics.Color
import com.adamessenmacher.oahu.runtime.OahuColor

/**
 * The contract color as a Compose color: its red, green and blue in sRGB and its alpha straight, not premultiplied, each
 * byte divided by 255. A screen converts a model's [OahuColor] with this one call, `category.color.toColor()`, and the
 * color's [Color.red], [Color.green], [Color.blue] and [Color.alpha] times 255 are the bytes again.
 */
public fun OahuColor.toColor(): Color = Color(red = red, green = green, blue = blue, alpha = alpha)
