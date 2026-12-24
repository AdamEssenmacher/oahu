import OahuRuntime
import SwiftUI
import Testing
import OahuSwiftUI

struct ColorTests {
    /// The color SwiftUI resolves for `color`, and the one it resolves for the four components in sRGB.
    @available(macOS 14, iOS 17, *)
    private func resolved(_ color: OahuColor) -> (converted: Color.Resolved, expected: Color.Resolved) {
        let converted = Color(color).resolve(in: EnvironmentValues())
        let expected = Color.Resolved(
            colorSpace: .sRGB, red: Float(color.red) / 255, green: Float(color.green) / 255,
            blue: Float(color.blue) / 255, opacity: Float(color.alpha) / 255)
        return (converted, expected)
    }

    // Each component takes every byte, with the others at other values, so a swapped component shows.
    @available(macOS 14, iOS 17, *)
    @Test func everyByteOfEachComponentIsExactInSRGB() {
        for byte in UInt8.min...UInt8.max {
            let color = OahuColor(red: byte, green: 255 - byte, blue: byte ^ 0x80, alpha: byte ^ 0x5a)
            let (converted, expected) = resolved(color)
            #expect(converted == expected, "\(color)")
            #expect((converted.red * 255).rounded() == Float(color.red), "\(color)")
            #expect((converted.green * 255).rounded() == Float(color.green), "\(color)")
            #expect((converted.blue * 255).rounded() == Float(color.blue), "\(color)")
            #expect((converted.opacity * 255).rounded() == Float(color.alpha), "\(color)")
        }
    }

    @available(macOS 14, iOS 17, *)
    @Test func theAlphaIsStraightAndOpaqueByDefault() {
        let opaque = resolved(OahuColor(red: 0x1e, green: 0x88, blue: 0xe5))
        #expect(opaque.converted == opaque.expected)
        #expect(opaque.converted.opacity == 1)
        // A transparent color keeps its own red, green and blue: they are not multiplied by the alpha.
        let clear = resolved(OahuColor(red: 255, green: 255, blue: 255, alpha: 0))
        #expect(clear.converted == clear.expected)
        // SwiftUI stores the components linear, where white is exactly 1. `red` is computed from that on each read, and
        // iOS 17.5 computes 0.99999994 for every white, `Color.white` too.
        #expect(clear.converted.linearRed == 1)
        #expect(clear.converted.linearGreen == 1)
        #expect(clear.converted.linearBlue == 1)
        #expect(clear.converted.opacity == 0)
    }
}
