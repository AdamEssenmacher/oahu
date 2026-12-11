/// A keyed list row's identity: its key, compared and hashed by its exact UTF-8 bytes.
///
/// Swift's `String` equality treats canonically equivalent strings as equal, so "é" written as one scalar and "e"
/// followed by a combining acute accent are one `String` but two keys, as the contract compares keys by their code
/// units. Use `OahuKey`, never `String` equality, wherever two keys are compared.
public struct OahuKey: Hashable, Sendable {
    /// The key's text as given to ``init(_:)``. Compare keys as `OahuKey`s, not by this string.
    public let string: String

    /// The key of the row whose key is `string`.
    public init(_ string: String) {
        var native = string
        // Native UTF-8 storage, so comparing and hashing read the bytes in place.
        native.makeContiguousUTF8()
        self.string = native
    }

    public static func == (lhs: OahuKey, rhs: OahuKey) -> Bool {
        let left = lhs.string.utf8
        let right = rhs.string.utf8
        guard left.count == right.count else { return false }
        let inPlace = left.withContiguousStorageIfAvailable { leftBytes in
            right.withContiguousStorageIfAvailable { rightBytes in leftBytes.elementsEqual(rightBytes) }
        }
        if let inPlace, let equal = inPlace { return equal }
        return left.elementsEqual(right)
    }

    public func hash(into hasher: inout Hasher) {
        let bytes = string.utf8
        hasher.combine(bytes.count)
        // Both paths feed the same bytes in one call, so equal keys hash equally whichever path each takes.
        if bytes.withContiguousStorageIfAvailable({ hasher.combine(bytes: UnsafeRawBufferPointer($0)) }) == nil {
            Array(bytes).withUnsafeBytes { hasher.combine(bytes: $0) }
        }
    }
}

/// A row of a keyed list. Generated row types conform through their `key` field, and SwiftUI identifies each row by
/// that key.
public protocol OahuKeyedRow: Identifiable where ID == OahuKey {
    /// The row's key, unique within its list.
    var key: String { get }
}

extension OahuKeyedRow {
    /// The row's key as its identity.
    public var id: OahuKey { OahuKey(key) }
}
