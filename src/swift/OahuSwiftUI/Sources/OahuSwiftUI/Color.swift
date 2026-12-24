import OahuRuntime
import SwiftUI

extension Color {
    /// The contract color as a SwiftUI color: its red, green and blue in sRGB and its alpha as the opacity, each byte
    /// divided by 255. A screen converts a model's `OahuColor` with this one call, `Color(category.color)`, and the
    /// resolved color's sRGB components times 255 round to the bytes again. Round them rather than truncate: SwiftUI
    /// computes a component when it is read, and can return one just below the byte's.
    public init(_ color: OahuColor) {
        self.init(
            .sRGB,
            red: Double(color.red) / 255,
            green: Double(color.green) / 255,
            blue: Double(color.blue) / 255,
            opacity: Double(color.alpha) / 255)
    }
}
