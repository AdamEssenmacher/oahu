/// A malformed value or bytes left over after a complete message.
public struct OahuFormatError: Error, Equatable {
    /// The rule the input broke.
    public enum Reason: Sendable {
        /// The input ended before the integer did.
        case truncatedVarUInt
        /// The tenth byte requested another byte.
        case varUIntTooLong
        /// A terminating tenth byte carried more than one bit.
        case varUIntOverflow
        /// The count exceeded the largest signed 32-bit integer.
        case countTooLarge
        /// The message continued after its value.
        case leftoverBytes
    }

    /// The cause of the rejection.
    public let reason: Reason
    /// The start of the malformed value, or the first leftover byte, counted from zero.
    public let offset: Int
}

/// Reads a message in order. A failed integer or count read leaves the cursor at the start of that value.
public struct OahuReader {
    private let input: UnsafeRawBufferPointer
    private var offset = 0

    /// Borrows the message bytes. The reader and any copies must stay within the buffer's lifetime.
    public init(_ input: UnsafeRawBufferPointer) {
        self.input = input
    }

    /// The number of bytes still available to read.
    public var remaining: Int { input.count - offset }

    /// Reads an unsigned LEB128 integer, accepting longer encodings up to ten bytes.
    public mutating func readVarUInt() throws(OahuFormatError) -> UInt64 {
        var cursor = offset
        var value: UInt64 = 0
        var shift = 0
        while cursor < input.count {
            let byte = input[cursor]
            cursor += 1

            // Only bit 63 remains. A continuation here is already too long, even at end of input.
            if shift == 63 {
                guard byte < 0x80 else { throw OahuFormatError(reason: .varUIntTooLong, offset: offset) }
                guard byte <= 1 else { throw OahuFormatError(reason: .varUIntOverflow, offset: offset) }
            }

            value |= UInt64(byte & 0x7f) << shift
            if byte < 0x80 {
                offset = cursor
                return value
            }
            shift += 7
        }
        throw OahuFormatError(reason: .truncatedVarUInt, offset: offset)
    }

    /// Reads a length or item count in the range 0 through 2,147,483,647.
    public mutating func readCount() throws(OahuFormatError) -> Int {
        let start = offset
        let value = try readVarUInt()
        guard value <= UInt64(Int32.max) else {
            offset = start
            throw OahuFormatError(reason: .countTooLarge, offset: start)
        }
        return Int(value)
    }

    /// Checks that the codec consumed the entire message before its value is applied.
    public func ensureEnd() throws(OahuFormatError) {
        guard remaining == 0 else { throw OahuFormatError(reason: .leftoverBytes, offset: offset) }
    }
}
