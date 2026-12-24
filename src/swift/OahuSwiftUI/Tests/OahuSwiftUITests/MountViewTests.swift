import Foundation
import SwiftUI
import Testing
@testable import OahuSwiftUI

/// The mount view, drawn in a window. What it draws is read from the screen's draw log and the model, not from pixels.
@MainActor
struct MountViewTests {
    @available(macOS 14, iOS 17, *)
    private struct Mounted {
        let id: Int64
        let screen: OahuScreen
        let preview: Greeting.Preview
        let log: DrawLog
    }

    @available(macOS 14, iOS 17, *)
    private func mount(_ title: String) -> Mounted {
        Warnings.capture()
        let log = DrawLog()
        var preview: Greeting.Preview!
        let model = Greeting.preview(title: title) { preview = $0 }
        let screen = OahuScreen(onClose: model.close) { GreetingScreen(model: model, log: log) }
        return Mounted(id: OahuMounts.register(screen), screen: screen, preview: preview, log: log)
    }

    @available(macOS 14, iOS 17, *)
    @Test func aRegisteredScreenIsDrawn() async {
        let mounted = mount("A")
        let stage = Stage(mounted.id)
        #expect(await stage.settle { mounted.log.last == "A" })
        await stage.tearDown()
        mounted.screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func aStateChangeRedrawsTheMountedScreen() async {
        let mounted = mount("A")
        let stage = Stage(mounted.id)
        #expect(await stage.settle { mounted.log.last == "A" })
        mounted.preview.setTitle("B")
        #expect(await stage.settle { mounted.log.last == "B" })
        await stage.tearDown()
        mounted.screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func twoMountsDrawAndRedrawApart() async {
        let first = mount("A")
        let second = mount("X")
        let stage = Stage(first.id, second.id)
        #expect(await stage.settle { first.log.last == "A" && second.log.last == "X" })
        first.preview.setTitle("B")
        #expect(await stage.settle { first.log.last == "B" })
        // SwiftUI may evaluate the second screen again for layout, but it draws no new title.
        #expect(second.log.titles.allSatisfy { $0 == "X" })
        await stage.tearDown()
        first.screen.close()
        second.screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func anIdNeverRegisteredDrawsNothing() async {
        let mounted = mount("A")
        let stage = Stage(mounted.id + 1_000)
        await stage.settle()
        #expect(mounted.log.titles.isEmpty)
        #expect(Warnings.naming(mounted.id + 1_000) == 1)
        await stage.tearDown()
        mounted.screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func aNewPlacementOfAnUnregisteredIdDrawsNothing() async {
        let mounted = mount("A")
        OahuMounts.unregister(mounted.id)
        let stage = Stage(mounted.id)
        await stage.settle()
        #expect(mounted.log.titles.isEmpty)
        #expect(Warnings.naming(mounted.id) == 1)
        await stage.tearDown()
        mounted.screen.close()
    }

    // An outgoing destination finishes its exit with the screen it resolved, while the stage around it redraws.
    @available(macOS 14, iOS 17, *)
    @Test func aPlacementResolvedBeforeUnregisterKeepsDrawing() async {
        let mounted = mount("A")
        let stage = Stage(mounted.id)
        #expect(await stage.settle { mounted.log.last == "A" })
        OahuMounts.unregister(mounted.id)
        stage.state.redraws += 1
        await stage.settle()
        mounted.preview.setTitle("B")
        #expect(await stage.settle { mounted.log.last == "B" })
        await stage.tearDown()
        mounted.screen.close()
    }

    // SwiftUI skips the mount view's body while its ID is unchanged, so no redraw of the stage evaluates the placement
    // again: the test above passes whether the placement keeps what it resolved or looks the ID up on each evaluation.
    // A bare stage evaluates the same placement again by giving it a new ID in place, here another registered screen's,
    // after the first is unregistered. It keeps drawing, and redrawing, the screen it resolved first, and never draws
    // the other.
    @available(macOS 14, iOS 17, *)
    @Test func aPlacementEvaluatedAgainAfterUnregisterKeepsWhatItResolved() async {
        let first = mount("A")
        let second = mount("X")
        let stage = Stage(first.id, bare: true)
        #expect(await stage.settle { first.log.last == "A" })
        OahuMounts.unregister(first.id)
        stage.state.ids = [second.id]
        await stage.settle()
        first.preview.setTitle("B")
        #expect(await stage.settle { first.log.last == "B" })
        #expect(!first.log.events.contains(DrawLog.left))
        #expect(second.log.events.isEmpty)
        await stage.tearDown()
        first.screen.close()
        second.screen.close()
    }

    // A list may let go of a row's views when it scrolls away and make them again on the way back. The row is the
    // same placement, so it keeps the screen it resolved, also after its ID was unregistered.
    @available(macOS 14, iOS 17, *)
    @Test func aPlacementScrolledAwayAndBackKeepsItsScreen() async {
        let mounted = mount("A")
        let stage = Stage(mounted.id, filler: 60)
        #expect(await stage.settle { mounted.log.last == "A" })
        OahuMounts.unregister(mounted.id)
        stage.state.scrollTarget = 59
        #if canImport(UIKit)
        #expect(await stage.settle { mounted.log.events.last == DrawLog.left })
        #else
        // The list in this window does not scroll on macOS, so there the placement never leaves.
        await stage.settle()
        #endif
        // Back to the placement's own row. The first filler row at the top leaves the placement above the list's edge,
        // in view only where the device's safe area insets the list, as an iPhone's does and an iPad's does not.
        stage.state.scrollTarget = mounted.id
        await stage.settle()
        mounted.preview.setTitle("B")
        #expect(await stage.settle { mounted.log.last == "B" })
        #expect(Warnings.naming(mounted.id) == 0)
        await stage.tearDown()
        mounted.screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func aPlacementKeepsTheModelUntilItLeaves() async {
        weak var model: Greeting?
        let log = DrawLog()
        var screen: OahuScreen?
        do {
            let greeting = Greeting.preview(title: "A")
            model = greeting
            screen = OahuScreen(onClose: greeting.close) { GreetingScreen(model: greeting, log: log) }
        }
        let id = OahuMounts.register(screen!)
        let stage = Stage(id)
        #expect(await stage.settle { log.last == "A" })
        // The host's order: unregister at the close request, then close and drop the handle.
        OahuMounts.unregister(id)
        screen?.close()
        screen = nil
        await stage.settle()
        #expect(model != nil)
        stage.state.ids = []
        #expect(await released {
            stage.render()
            return model == nil
        })
        await stage.tearDown()
    }

    // An outgoing destination keeps drawing what it resolved after its ID is unregistered, however often its
    // placement's initializer runs again, and logs nothing. SwiftUI may skip that initializer while the ID is
    // unchanged, so a bare stage runs it by giving the same placement, in place, an ID that is not registered either.
    @available(macOS 14, iOS 17, *)
    @Test func aPlacementEvaluatedAgainAfterUnregisterLogsNothing() async {
        let mounted = mount("A")
        let gone = mount("X")
        OahuMounts.unregister(gone.id)
        let stage = Stage(mounted.id, bare: true)
        #expect(await stage.settle { mounted.log.last == "A" })
        OahuMounts.unregister(mounted.id)
        stage.state.ids = [gone.id]
        await stage.settle()
        mounted.preview.setTitle("B")
        #expect(await stage.settle { mounted.log.last == "B" })
        #expect(Warnings.naming(mounted.id) == 0)
        #expect(Warnings.naming(gone.id) == 0)
        await stage.tearDown()
        mounted.screen.close()
        gone.screen.close()
    }

    // A placement that found nothing logs once, however often it is evaluated again, and also after the record of
    // named IDs has let go of its ID. A bare stage evaluates it again by giving it, in place, another ID that is not
    // registered, then its own.
    @available(macOS 14, iOS 17, *)
    @Test func aPlacementThatFoundNothingLogsOnce() async {
        let mounted = mount("A")
        let other = mount("X")
        OahuMounts.unregister(mounted.id)
        OahuMounts.unregister(other.id)
        let stage = Stage(mounted.id, bare: true)
        await stage.settle()
        #expect(Warnings.naming(mounted.id) == 1)
        var filler = Int64.max
        while OahuMounts.unresolved.ids.contains(mounted.id) {
            _ = OahuMounts.unresolved.insert(filler)
            filler -= 1
        }
        stage.state.ids = [other.id]
        await stage.settle()
        stage.state.ids = [mounted.id]
        await stage.settle()
        #expect(Warnings.naming(mounted.id) == 1)
        #expect(Warnings.naming(other.id) == 0)
        await stage.tearDown()
        mounted.screen.close()
        other.screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func aDifferentIdAtTheSamePlaceIsANewPlacement() async {
        let first = mount("A")
        let second = mount("X")
        let stage = Stage(first.id)
        #expect(await stage.settle { first.log.last == "A" })
        stage.state.ids = [second.id]
        #expect(await stage.settle { second.log.last == "X" })
        await stage.tearDown()
        first.screen.close()
        second.screen.close()
    }
}

/// The warnings the mount views write, kept in place of the unified log once a test captures them. Tests run side by
/// side, so each counts only the lines that name its own IDs.
@MainActor
enum Warnings {
    private static var lines: [String] = []

    static func capture() {
        OahuMounts.warn = { lines.append($0) }
    }

    /// The lines that name `id`, each in full.
    static func naming(_ id: Int64) -> Int {
        lines.filter { $0 == OahuMounts.unresolvedMessage(id) }.count
    }
}
