import Foundation

/// A value the wire format cannot represent.
public enum OahuWriteError: Error, Equatable {
    /// A count was below zero.
    case negativeCount
    /// A count exceeded the largest signed 32-bit integer.
    case countTooLarge
    /// A Swift Int was outside the signed 32-bit range of a contract int.
    case intOverflow
    /// A date was nonfinite or outside UTC years 0001 through 9999.
    case instantOutOfRange
}

/// Builds one message by appending values in wire order.
public struct OahuWriter {
    private var bytes: [UInt8] = []

    /// Starts an empty message.
    public init() {}

    /// Writes the shortest unsigned LEB128 encoding of the value.
    public mutating func writeVarUInt(_ value: UInt64) {
        var rest = value
        repeat {
            let group = UInt8(rest & 0x7f)
            rest >>= 7
            bytes.append(rest == 0 ? group : group | 0x80)
        } while rest != 0
    }

    /// Writes a length or item count. An invalid count leaves the buffer unchanged.
    public mutating func writeCount(_ count: Int) throws(OahuWriteError) {
        guard count >= 0 else { throw OahuWriteError.negativeCount }
        guard count <= Int32.max else { throw OahuWriteError.countTooLarge }
        writeVarUInt(UInt64(count))
    }

    /// Writes one byte, zero for false or one for true.
    public mutating func writeBool(_ value: Bool) {
        bytes.append(value ? 1 : 0)
    }

    /// Writes a signed 32-bit integer using the same encoding as a long of equal value.
    public mutating func writeInt(_ value: Int32) {
        writeLong(Int64(value))
    }

    /// Writes a Swift Int as a contract int, throwing before writing if it cannot fit in 32 bits.
    public mutating func writeInt(exactly value: Int) throws(OahuWriteError) {
        guard let number = Int32(exactly: value) else { throw OahuWriteError.intOverflow }
        writeInt(number)
    }

    /// Writes a signed 64-bit integer using zigzag and the shortest unsigned encoding.
    public mutating func writeLong(_ value: Int64) {
        let zigzag = (value << 1) ^ (value >> 63)
        writeVarUInt(UInt64(bitPattern: zigzag))
    }

    /// Writes the eight bytes of the double's bit pattern in little-endian order.
    public mutating func writeDouble(_ value: Double) {
        Swift.withUnsafeBytes(of: value.bitPattern.littleEndian) { bytes.append(contentsOf: $0) }
    }

    /// Writes the UTF-8 byte count and payload. An oversized count leaves the buffer unchanged.
    public mutating func writeString(_ value: String) throws(OahuWriteError) {
        let utf8 = value.utf8
        try writeCount(utf8.count)
        bytes.append(contentsOf: utf8)
    }

    /// Writes Unix milliseconds, rounding down between representable wire instants.
    /// A nonfinite or out-of-range date leaves the buffer unchanged.
    public mutating func writeInstant(_ value: Date) throws(OahuWriteError) {
        try writeLong(WireInstant.milliseconds(value))
    }

    /// Writes a signed duration in 100-nanosecond ticks.
    public mutating func writeDurationTicks(_ ticks: Int64) {
        writeLong(ticks)
    }

    /// Writes four straight-alpha sRGB bytes in red, green, blue, alpha order.
    public mutating func writeColor(_ color: OahuColor) {
        bytes.append(color.red)
        bytes.append(color.green)
        bytes.append(color.blue)
        bytes.append(color.alpha)
    }

    /// Writes one nullable presence byte. When true, follow it with the payload.
    public mutating func writePresence(_ present: Bool) {
        writeBool(present)
    }

    /// Lends the written bytes to the caller for the duration of the closure.
    public func withUnsafeBytes<Result>(_ body: (UnsafeRawBufferPointer) throws -> Result) rethrows -> Result {
        try bytes.withUnsafeBytes(body)
    }
}
