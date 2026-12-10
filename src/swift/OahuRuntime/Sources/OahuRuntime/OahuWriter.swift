/// A value the wire format cannot represent.
public enum OahuWriteError: Error, Equatable {
    /// A count was below zero.
    case negativeCount
    /// A count exceeded the largest signed 32-bit integer.
    case countTooLarge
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

    /// Lends the written bytes to the caller for the duration of the closure.
    public func withUnsafeBytes<Result>(_ body: (UnsafeRawBufferPointer) throws -> Result) rethrows -> Result {
        try bytes.withUnsafeBytes(body)
    }
}
