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
        /// The input ended before the boolean byte.
        case truncatedBool
        /// The boolean byte was neither zero nor one.
        case invalidBool
        /// The decoded integer was outside the signed 32-bit range.
        case intOverflow
        /// Fewer than eight bytes remained for the double.
        case truncatedDouble
        /// The string length exceeded the bytes available after its count.
        case stringLengthExceedsBytes
        /// The string payload contained malformed UTF-8.
        case invalidUTF8
        /// The message continued after its value.
        case leftoverBytes
    }

    /// The cause of the rejection.
    public let reason: Reason
    /// The start of the malformed value, or the first leftover byte, counted from zero.
    public let offset: Int
}

/// Reads a message in order. A failed primitive read leaves the cursor at the start of that value.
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

    /// Reads one byte, accepting only zero for false and one for true.
    public mutating func readBool() throws(OahuFormatError) -> Bool {
        guard remaining > 0 else { throw OahuFormatError(reason: .truncatedBool, offset: offset) }
        let byte = input[offset]
        guard byte <= 1 else { throw OahuFormatError(reason: .invalidBool, offset: offset) }
        offset += 1
        return byte == 1
    }

    /// Reads a signed 32-bit integer. Only the value determines whether it fits, even in a longer encoding.
    public mutating func readInt() throws(OahuFormatError) -> Int32 {
        let start = offset
        let value = try readLong()
        guard let result = Int32(exactly: value) else {
            offset = start
            throw OahuFormatError(reason: .intOverflow, offset: start)
        }
        return result
    }

    /// Reads a signed 64-bit integer by undoing zigzag encoding.
    public mutating func readLong() throws(OahuFormatError) -> Int64 {
        let encoded = try readVarUInt()
        // An odd encoding complements the high 63 bits. Both conversions fit even for UInt64.max.
        return Int64(encoded >> 1) ^ -Int64(encoded & 1)
    }

    /// Reads a little-endian IEEE 754 binary64 value at any byte offset.
    public mutating func readDouble() throws(OahuFormatError) -> Double {
        guard remaining >= 8 else { throw OahuFormatError(reason: .truncatedDouble, offset: offset) }
        let bits = input.loadUnaligned(fromByteOffset: offset, as: UInt64.self)
        offset += 8
        return Double(bitPattern: UInt64(littleEndian: bits))
    }

    /// Reads a byte count followed by exactly that many bytes of well-formed UTF-8.
    public mutating func readString() throws(OahuFormatError) -> String {
        let start = offset
        let length = try readCount()
        guard length <= remaining else {
            offset = start
            throw OahuFormatError(reason: .stringLengthExceedsBytes, offset: start)
        }
        let end = offset + length
        let payload = UnsafeRawBufferPointer(rebasing: input[offset..<end])
        guard Self.isValidUTF8(payload) else {
            offset = start
            throw OahuFormatError(reason: .invalidUTF8, offset: start)
        }
        offset = end
        return String(decoding: payload, as: UTF8.self)
    }

    private static func isValidUTF8(_ payload: UnsafeRawBufferPointer) -> Bool {
        var decoder = UTF8()
        var bytes = payload.makeIterator()
        while true {
            switch decoder.decode(&bytes) {
            case .scalarValue: continue
            case .emptyInput: return true
            case .error: return false
            }
        }
    }

    /// Checks that the codec consumed the entire message before its value is applied.
    public func ensureEnd() throws(OahuFormatError) {
        guard remaining == 0 else { throw OahuFormatError(reason: .leftoverBytes, offset: offset) }
    }
}
