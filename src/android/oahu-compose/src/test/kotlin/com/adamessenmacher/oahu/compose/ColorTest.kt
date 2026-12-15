package com.adamessenmacher.oahu.compose

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.colorspace.ColorSpaces
import com.adamessenmacher.oahu.runtime.OahuColor
import kotlin.math.roundToInt
import org.junit.Assert.assertEquals
import org.junit.Test

class ColorTest {
    /** The Compose color built from the four components in sRGB with straight alpha. */
    private fun expected(color: OahuColor) = Color(color.red, color.green, color.blue, color.alpha)

    private fun assertExact(color: OahuColor) {
        val converted = color.toColor()
        assertEquals("$color", expected(color), converted)
        assertEquals("$color", ColorSpaces.Srgb, converted.colorSpace)
        assertEquals("$color", color.red, (converted.red * 255).roundToInt())
        assertEquals("$color", color.green, (converted.green * 255).roundToInt())
        assertEquals("$color", color.blue, (converted.blue * 255).roundToInt())
        assertEquals("$color", color.alpha, (converted.alpha * 255).roundToInt())
    }

    // Each component takes every byte, with the others at other values, so a swapped component shows.
    @Test
    fun everyByteOfEachComponentIsExactInSrgb() {
        for (byte in 0..255) {
            assertExact(OahuColor(red = byte, green = 255 - byte, blue = byte xor 0x80, alpha = byte xor 0x5a))
        }
    }

    @Test
    fun theAlphaIsStraightAndOpaqueByDefault() {
        val opaque = OahuColor(0x1e, 0x88, 0xe5)
        assertExact(opaque)
        assertEquals(1f, opaque.toColor().alpha)
        assertEquals(Color(0xff1e88e5), opaque.toColor())
        // A transparent color keeps its own red, green and blue: they are not multiplied by the alpha.
        val clear = OahuColor(255, 255, 255, 0)
        assertExact(clear)
        assertEquals(1f, clear.toColor().red)
        assertEquals(0f, clear.toColor().alpha)
        assertEquals(Color(0x00ffffff), clear.toColor())
        // Red at half opacity keeps full red, not the premultiplied 0x80.
        assertEquals(Color(0x80ff0000), OahuColor(255, 0, 0, 128).toColor())
    }
}
