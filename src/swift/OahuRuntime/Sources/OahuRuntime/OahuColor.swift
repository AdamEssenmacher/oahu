/// An sRGB color with four byte components and straight alpha.
@frozen
public struct OahuColor: Hashable, Sendable {
    /// The red component, from 0 to 255.
    public let red: UInt8
    /// The green component, from 0 to 255.
    public let green: UInt8
    /// The blue component, from 0 to 255.
    public let blue: UInt8
    /// The opacity, from 0 (transparent) to 255 (opaque).
    public let alpha: UInt8

    /// Creates a color, using full opacity when alpha is omitted.
    @inlinable
    public init(red: UInt8, green: UInt8, blue: UInt8, alpha: UInt8 = 255) {
        self.red = red
        self.green = green
        self.blue = blue
        self.alpha = alpha
    }
}
