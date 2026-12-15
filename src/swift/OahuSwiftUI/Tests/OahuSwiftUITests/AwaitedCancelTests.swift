import Foundation
import Observation
import OahuRuntime
import SwiftUI
import Testing
@testable import OahuSwiftUI

// A hand-written stand-in for the model the emitter generates, for this contract:
//
//     public interface ILoader
//     {
//         Task First(CancellationToken cancellation);    // member 0
//         Task Second(CancellationToken cancellation);   // member 1
//     }
//
// Only the awaited forms, which are what SwiftUI's `.task` calls.
@available(macOS 14, iOS 17, *)
@MainActor
final class Loader {
    let connection: OahuConnection

    init(connection: OahuConnection) {
        self.connection = connection
    }

    func first() async {
        await connection.runAwaited(0) { (_: inout OahuWriter) throws(OahuWriteError) in }
    }

    func second() async {
        await connection.runAwaited(1) { (_: inout OahuWriter) throws(OahuWriteError) in }
    }
}

/// Whether the screen shows its first view, and the members whose awaited calls have returned, in order.
@available(macOS 14, iOS 17, *)
@Observable
@MainActor
final class LoaderState {
    var showsFirst = true
    var returned: [Int32] = []
}

/// The app's screen: two views, each awaiting a call in its own `.task`, as a view that loads while it is shown does.
@available(macOS 14, iOS 17, *)
struct LoaderScreen: View {
    let model: Loader
    let state: LoaderState

    var body: some View {
        VStack {
            if state.showsFirst {
                Text("First")
                    .task {
                        await model.first()
                        state.returned.append(0)
                    }
            }
            Text("Second")
                .task {
                    await model.second()
                    state.returned.append(1)
                }
        }
    }
}

/// A port that answers every awaited run false, as C# does while the method's `Task` runs, and records each awaited
/// run and each cancel. The test completes a call through the sink, as C# does when the `Task` ends.
private final class AwaitingPort: NSObject, OahuPort {
    nonisolated(unsafe) private(set) var sink: OahuSink?
    nonisolated(unsafe) private(set) var runs: [(member: Int32, call: Int64)] = []
    nonisolated(unsafe) private(set) var cancels: [Int64] = []
    nonisolated(unsafe) private(set) var faults: [String] = []

    func connect(_ sink: OahuSink) { self.sink = sink }
    func subscribe(_ stream: Int32) {}
    func unsubscribe(_ stream: Int32) {}
    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int) {}

    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool {
        runs.append((member, call))
        return false
    }

    func cancel(_ call: Int64) { cancels.append(call) }
    func reportFault(_ message: String) { faults.append(message) }

    func call(of member: Int32) -> Int64? { runs.first { $0.member == member }?.call }
}

/// A call awaited in a view's `.task`, on a screen placed with a mount view: SwiftUI cancels the task when the view
/// leaves the hierarchy, and the connection asks the port to cancel that call alone.
@MainActor
struct AwaitedCancelTests {
    @available(macOS 14, iOS 17, *)
    @Test func aViewThatGoesAwayCancelsItsAwaitedCallAndOnlyThatOne() async throws {
        let port = AwaitingPort()
        let connection = OahuConnection(port: port)
        let model = Loader(connection: connection)
        let state = LoaderState()
        let screen = OahuScreen(onClose: connection.close) { LoaderScreen(model: model, state: state) }
        let id = OahuMounts.register(screen)
        let stage = Stage(id)

        #expect(await stage.settle { port.runs.count == 2 })
        let first = try #require(port.call(of: 0))
        let second = try #require(port.call(of: 1))
        #expect(port.cancels.isEmpty)

        // The first view leaves the hierarchy; the screen, its mount view and the second view stay.
        state.showsFirst = false
        #expect(await stage.settle { !port.cancels.isEmpty })
        await stage.settle()
        #expect(port.cancels == [first])
        #expect(!port.cancels.contains(second))
        #expect(!connection.isClosed)

        // Cancelling asks: the cancelled call still waits for its completion, and the other call for its own.
        await stage.settle()
        #expect(state.returned.isEmpty)

        let sink = try #require(port.sink)
        sink.complete(first)
        #expect(await stage.settle { state.returned == [0] })
        await stage.settle()
        #expect(state.returned == [0])
        #expect(port.cancels == [first])
        #expect(port.faults.isEmpty)

        OahuMounts.unregister(id)
        await stage.tearDown()
        screen.close()
        withExtendedLifetime(port) {}
    }
}
