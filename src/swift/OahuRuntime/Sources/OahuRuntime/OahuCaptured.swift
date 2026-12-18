import Foundation

/// Decodes the values a generated preview catalog carries: the replays a C# preview fixture's view model gave when its
/// previews were captured, each as the base64 of its bytes, decoded with the generated codecs.
///
/// Generated code calls it, and an app does not: its leading underscore keeps it out of an app's completions, and any
/// release can change it. A value that does not decode stops the process with `fatalError`, so the preview shows the
/// message: the catalog was generated from the contract its codecs read, so this is a capture that does not match it.
@frozen
public enum _OahuCaptured {
    /// The whole message of a state's or an editable's replay, read with `read`.
    public static func value<Value>(
        _ base64: String, read: (inout OahuReader) throws(OahuFormatError) -> Value
    ) -> Value {
        do throws(CapturedValueError) {
            return try decodeValue(base64, read: read)
        } catch {
            fatalError(error.message)
        }
    }

    /// The rows of a keyed list's replay, a clear and then an insert of each row at the end, read with `readRow`.
    public static func rows<Row>(
        _ base64: String, readRow: (inout OahuReader) throws(OahuFormatError) -> Row
    ) -> [Row] {
        do throws(CapturedValueError) {
            return try decodeRows(base64, readRow: readRow)
        } catch {
            fatalError(error.message)
        }
    }

    static func decodeValue<Value>(
        _ base64: String, read: (inout OahuReader) throws(OahuFormatError) -> Value
    ) throws(CapturedValueError) -> Value {
        var reader = OahuReader(try bytes(base64))
        do throws(OahuFormatError) {
            let value = try read(&reader)
            try reader.ensureEnd()
            return value
        } catch {
            throw CapturedValueError(message: "A preview's value does not decode: \(error.reason) at byte \(error.offset).")
        }
    }

    static func decodeRows<Row>(
        _ base64: String, readRow: (inout OahuReader) throws(OahuFormatError) -> Row
    ) throws(CapturedValueError) -> [Row] {
        let operations = try decodeValue(base64) { (reader: inout OahuReader) throws(OahuFormatError) in
            try reader.readBatch(readRow)
        }
        guard case .clear = operations.first else { throw notAReplay }
        var rows: [Row] = []
        rows.reserveCapacity(operations.count - 1)
        for operation in operations.dropFirst() {
            guard case .insert(let index, let row) = operation, index == rows.count else { throw notAReplay }
            rows.append(row)
        }
        return rows
    }

    private static var notAReplay: CapturedValueError {
        CapturedValueError(message: "A preview's keyed list is not a replay: a clear, then an insert of each row at the end.")
    }

    private static func bytes(_ base64: String) throws(CapturedValueError) -> [UInt8] {
        guard let data = Data(base64Encoded: base64) else {
            throw CapturedValueError(message: "A preview's value is not base64.")
        }
        return [UInt8](data)
    }
}

/// Why a captured value does not decode.
struct CapturedValueError: Error {
    let message: String
}
