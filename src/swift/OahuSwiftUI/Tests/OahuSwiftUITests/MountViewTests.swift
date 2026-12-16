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
        #expect(OahuMounts.unresolved.ids.contains(mounted.id + 1_000))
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
        #expect(OahuMounts.unresolved.ids.contains(mounted.id))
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
        await stage.settle()
        stage.state.scrollTarget = 0
        await stage.settle()
        mounted.preview.setTitle("B")
        #expect(await stage.settle { mounted.log.last == "B" })
        #expect(!OahuMounts.unresolved.ids.contains(mounted.id))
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
    // placement's initializer runs again, and logs nothing. SwiftUI may skip that initializer while the ID is unchanged,
    // so a bare stage runs it by giving the same placement, in place, an ID that is not registered either.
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
        #expect(!OahuMounts.unresolved.ids.contains(mounted.id))
        #expect(!OahuMounts.unresolved.ids.contains(gone.id))
        await stage.tearDown()
        mounted.screen.close()
        gone.screen.close()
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
