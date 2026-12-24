import Foundation

/// Runs an Objective-C entry point's work on the main actor, or stops the process with `message` when the call came
/// from another thread.
///
/// The check is the entry point's own: a main-actor `@objc` method would trap in its thunk with a message that names
/// no Oahu rule. Nothing can be thrown across to .NET, so a broken rule ends the process with
/// ``endProcess(_:file:line:)``, as the runtime's faults do.
func onMainThread<T>(_ message: @autoclosure () -> String, _ body: @MainActor () -> T) -> T {
    guard Thread.isMainThread else { endProcess(message()) }
    // The result stays on the main thread, where the caller already is, so it need not be Sendable.
    nonisolated(unsafe) var result: T?
    MainActor.assumeIsolated { result = body() }
    return result!
}
