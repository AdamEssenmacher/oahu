import Foundation

/// One step of a recorded session, as `tests/conformance/sessions/README.md` gives it. Numbers are the data; a value
/// tree is read only for a keyed list's rows.
struct SessionStep {
    let index: Int
    let direction: String
    let action: String
    let stream: Int32?
    let member: Int32?
    let inside: Int?
    let bytes: [UInt8]
    /// A keyed-list message's rows after it: each row's key, text and rank.
    let rows: [Row]?
    /// For a refused batch, the index of the operation refused.
    let refusedOperation: Int?

    struct Row: Equatable, CustomStringConvertible {
        let key: String
        let text: String
        let rank: Int32

        var description: String { "\(key)|\(text)|\(rank)" }
    }

    var isMessage: Bool { direction == "to-native" && action == "message" }
}

/// A recorded session file of `tests/conformance/sessions`, read from the checkout.
struct SessionFile {
    let name: String
    let hash: UInt64
    let signature: [String]
    let steps: [SessionStep]

    /// The folder of the session files: this file is `tests/swift/EmitterConformance/Tests/SessionsTests/SessionFile.swift`.
    static let folder = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("conformance/sessions")

    init(_ file: String) throws {
        name = file
        let data = try Data(contentsOf: SessionFile.folder.appendingPathComponent(file))
        guard let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else { throw Failure("not an object") }
        guard root["format"] as? Int == 1 else { throw Failure("a format this player does not know: \(root["format"] ?? "none")") }
        guard let hex = root["hash"] as? String, let hash = UInt64(hex, radix: 16) else { throw Failure("no hash") }
        self.hash = hash
        signature = root["signature"] as? [String] ?? []
        steps = try (root["steps"] as? [[String: Any]] ?? []).enumerated().map { at, step in
            guard step["step"] as? Int == at else { throw Failure("step \(at) is not numbered \(at)") }
            return SessionStep(
                index: at,
                direction: step["direction"] as? String ?? "",
                action: step["action"] as? String ?? "",
                stream: (step["stream"] as? Int).map(Int32.init),
                member: (step["member"] as? Int).map(Int32.init),
                inside: step["inside"] as? Int,
                bytes: try Self.bytes(step["hex"] as? String ?? ""),
                rows: (step["rows"] as? [[String: Any]])?.map { row in
                    SessionStep.Row(key: row["Key"] as? String ?? "", text: row["Text"] as? String ?? "", rank: Int32(row["Rank"] as? Int ?? 0))
                },
                refusedOperation: (step["refused"] as? [String: Any])?["operation"] as? Int)
        }
    }

    private static func bytes(_ hex: String) throws -> [UInt8] {
        let digits = Array(hex.utf8)
        guard digits.count % 2 == 0 else { throw Failure("hex of odd length") }
        return try stride(from: 0, to: digits.count, by: 2).map { at in
            guard let byte = UInt8(String(decoding: digits[at..<at + 2], as: UTF8.self), radix: 16) else { throw Failure("not hex: \(hex)") }
            return byte
        }
    }

    struct Failure: Error, CustomStringConvertible {
        let description: String

        init(_ description: String) {
            self.description = description
        }
    }
}
