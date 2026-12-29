// Experiment, not for main: a copy of onMoveRow that writes down each drop, and the same list without Oahu.
import OahuRuntime
import Foundation
import SwiftUI

extension DynamicViewContent {
    @MainActor
    func loggedMoveRow<Row: OahuKeyedRow>(
        in rows: @escaping @MainActor () -> OahuKeyedList<Row>,
        perform: @escaping @MainActor (_ from: Int, _ to: Int) -> Void
    ) -> some DynamicViewContent {
        onMove { offsets, toOffset in
            MainActor.assumeIsolated {
                moveLog("drop \(Array(offsets)) to \(toOffset)")
                RowDrag(offsets: offsets, toOffset: toOffset, rows: rows()).perform(rows: rows) { from, to in
                    moveLog("call from \(from) to \(to)")
                    perform(from, to)
                }
                moveLog("model \(rows().map(\.id.string).joined(separator: ", "))")
            }
        }
    }
}
struct RowDrag: Equatable {
    let keys: [OahuKey]
    let anchor: OahuKey?
    init<Row: OahuKeyedRow>(offsets: IndexSet, toOffset: Int, rows: OahuKeyedList<Row>) {
        keys = offsets.filter { rows.indices.contains($0) }.map { rows[$0].id }
        let start = min(max(toOffset, 0), rows.count)
        anchor = (start..<rows.count).first { !offsets.contains($0) }.map { rows[$0].id }
    }

    enum Step: Equatable {
        case move(from: Int, to: Int)
        case skip
        case stop
    }
    func step<Row: OahuKeyedRow>(for key: OahuKey, before: OahuKey?, in rows: OahuKeyedList<Row>) -> Step {
        guard let from = rows.index(forKey: key) else { return .skip }
        let insertion: Int
        if let before {
            guard let index = rows.index(forKey: before) else { return .stop }
            insertion = index
        } else {
            insertion = rows.count
        }
        let to = from < insertion ? insertion - 1 : insertion
        return to == from ? .skip : .move(from: from, to: to)
    }
    @MainActor
    func perform<Row: OahuKeyedRow>(
        rows: @MainActor () -> OahuKeyedList<Row>, move: @MainActor (_ from: Int, _ to: Int) -> Void
    ) {
        var placed: [OahuKey] = []
        for key in keys.reversed() {
            let current = rows()
            let before = placed.last { current.contains(key: $0) } ?? anchor
            switch step(for: key, before: before, in: current) {
            case let .move(from, to):
                move(from, to)
                placed.append(key)
            case .skip:
                if current.contains(key: key) { placed.append(key) }
            case .stop:
                return
            }
        }
    }
}

private let logFile = URL.documentsDirectory.appending(path: "move.log")

func moveLog(_ text: String) {
    let line = Data("\(Date().formatted(.iso8601.time(includingFractionalSeconds: true))) swift \(text)\n".utf8)
    if let file = try? FileHandle(forWritingTo: logFile) {
        _ = try? file.seekToEnd()
        try? file.write(contentsOf: line)
        try? file.close()
    } else {
        try? line.write(to: logFile)
    }
}

@MainActor @Observable
final class PlainTasks {
    static let on = ProcessInfo.processInfo.environment["OAHU_PLAIN_LIST"] == "1"
    struct Row: Identifiable {
        let id: OahuKey
        let title: String
        let isFavorite: Bool
    }
    var tasks: [Row] = []
    var order: String { tasks.map(\.title).joined(separator: ", ") }
    func load(_ rows: OahuKeyedList<TaskRow>) {
        tasks = rows.enumerated().map { Row(id: $1.id, title: $1.title, isFavorite: $0 == 0) }
    }
}
