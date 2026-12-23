import Foundation
import SwiftUI
import Testing
@testable import OahuSwiftUI

// Each broken rule stops the process with a message for the developer. Exit tests run on the build machine only.
// The container's own rules are checked through presentContainer, which the iOS-only viewController calls with
// the hosting controller's construction.
#if compiler(>=6.2) && os(macOS)
/// A handle that is not the SwiftUI library's.
private final class ForeignHandle: NSObject, OahuScreenHandle {
    func close() {}
}

private func errorOutput(_ result: ExitTest.Result?) -> String {
    String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
}

struct StopTests {
    @Test func registeringOffTheMainThreadStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            let screen = await MainActor.run { OahuScreen(onClose: {}) { EmptyView() } }
            _ = OahuMounts.register(screen)
        }
        #expect(errorOutput(result).contains("Register a mount on the main thread."))
    }

    @Test func unregisteringOffTheMainThreadStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            OahuMounts.unregister(1)
        }
        #expect(errorOutput(result).contains("Unregister a mount on the main thread."))
    }

    @Test func closingOffTheMainThreadStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            let screen = await MainActor.run { OahuScreen(onClose: {}) { EmptyView() } }
            screen.close()
        }
        #expect(errorOutput(result).contains("Close a screen on the main thread."))
    }

    @Test func registeringAForeignHandleStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run { _ = OahuMounts.register(ForeignHandle()) }
        }
        #expect(errorOutput(result).contains("The screen handle is not an OahuScreen, so it has no SwiftUI content to mount."))
    }

    @Test func registeringAScreenTwiceStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let screen = OahuScreen(onClose: {}) { EmptyView() }
                _ = OahuMounts.register(screen)
                _ = OahuMounts.register(screen)
            }
        }
        #expect(errorOutput(result).contains("This screen already has a mount."))
    }

    @Test func registeringAClosedScreenStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let screen = OahuScreen(onClose: {}) { EmptyView() }
                screen.close()
                _ = OahuMounts.register(screen)
            }
        }
        #expect(errorOutput(result).contains("This screen is closed."))
    }

    @Test func readingTheContainerOffTheMainThreadStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            let screen = await MainActor.run { OahuScreen(onClose: {}) { EmptyView() } }
            _ = screen.presentContainer { _ in 0 }
        }
        #expect(errorOutput(result).contains("Read a screen's view controller on the main thread."))
    }

    @Test func readingTheContainerOfAMountedScreenStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let screen = OahuScreen(onClose: {}) { EmptyView() }
                _ = OahuMounts.register(screen)
                _ = screen.presentContainer { _ in 0 }
            }
        }
        #expect(errorOutput(result).contains("This screen already has a mount."))
    }

    @Test func mountingAScreenWithAContainerStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let screen = OahuScreen(onClose: {}) { EmptyView() }
                _ = screen.presentContainer { _ in 0 }
                _ = OahuMounts.register(screen)
            }
        }
        #expect(errorOutput(result).contains("This screen already has a container."))
    }

    @Test func readingTheContainerAfterCloseStops() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let screen = OahuScreen(onClose: {}) { EmptyView() }
                _ = screen.presentContainer { _ in 0 }
                screen.close()
                _ = screen.presentContainer { _ in 0 }
            }
        }
        #expect(errorOutput(result).contains("This screen is closed."))
    }
}
#endif
