import Observation
@testable import OahuSwiftUI
import SwiftUI
#if canImport(UIKit)
import UIKit
#else
import AppKit
#endif

/// What the stage shows: one mount view for each ID, in order, and a counter that redraws the stage itself. A
/// scrolling stage puts them in a list, above `filler` tall rows. A bare stage places the mount view's placement
/// itself, without the mount view's identity, so a new ID at a position is a later evaluation of the same placement.
@available(macOS 14, iOS 17, *)
@Observable
@MainActor
final class StageState {
    var ids: [Int64]
    var redraws = 0
    let filler: Int
    let bare: Bool

    init(ids: [Int64], filler: Int = 0, bare: Bool = false) {
        self.ids = ids
        self.filler = filler
        self.bare = bare
    }
}

/// The app's own hierarchy, which places mount views.
@available(macOS 14, iOS 17, *)
struct StageView: View {
    let state: StageState

    var body: some View {
        if state.filler == 0 {
            // Keyed by position, as an app's fixed slot is: a new ID at a position changes the same mount view's ID in
            // place, so only the mount view's own identity makes it a new placement.
            VStack {
                ForEach(state.ids.indices, id: \.self) { position in
                    if state.bare {
                        MountPlacement(id: state.ids[position])
                    } else {
                        // Reads the counter, so each redraw makes the mount view again, as an app's body may.
                        OahuMountView(id: state.ids[position])
                            .help("\(state.redraws)")
                    }
                }
                Text("\(state.redraws)")
            }
        } else {
            List {
                ForEach(state.ids, id: \.self) { id in
                    OahuMountView(id: id)
                }
                ForEach(0..<state.filler, id: \.self) { row in
                    Text("Row \(row)").frame(height: 120)
                }
            }
        }
    }
}

/// A window that hosts the stage: a hosting controller on iOS, a hosting view on macOS.
@available(macOS 14, iOS 17, *)
@MainActor
final class Stage {
    let state: StageState
    #if canImport(UIKit)
    private let window = UIWindow(frame: CGRect(x: 0, y: 0, width: 320, height: 480))
    private let controller: UIHostingController<StageView>
    #else
    private let window = NSWindow(
        contentRect: NSRect(x: 0, y: 0, width: 320, height: 480), styleMask: [.titled], backing: .buffered,
        defer: false)
    private let view: NSHostingView<StageView>
    #endif

    init(_ ids: Int64..., filler: Int = 0, bare: Bool = false) {
        state = StageState(ids: ids, filler: filler, bare: bare)
        #if canImport(UIKit)
        controller = UIHostingController(rootView: StageView(state: state))
        window.rootViewController = controller
        window.isHidden = false
        #else
        view = NSHostingView(rootView: StageView(state: state))
        window.isReleasedWhenClosed = false
        window.contentView = view
        window.orderFrontRegardless()
        #endif
        render()
    }

    func render() {
        #if canImport(UIKit)
        controller.view.setNeedsLayout()
        controller.view.layoutIfNeeded()
        #else
        view.needsLayout = true
        view.layoutSubtreeIfNeeded()
        #endif
    }

    /// Scrolls the list so that the row at `position`, counted over the mount views and then the filler rows, is in
    /// view. Returns false when the window holds no list. It moves the platform's own list: in this window a
    /// `ScrollViewReader` does not move the list on macOS 27.
    func scroll(toRow position: Int) -> Bool {
        #if canImport(UIKit)
        guard let list = Self.find(UICollectionView.self, in: controller.view) else { return false }
        list.scrollToItem(at: IndexPath(item: position, section: 0), at: .top, animated: false)
        #else
        guard let list = Self.find(NSTableView.self, in: view) else { return false }
        list.scrollRowToVisible(position)
        #endif
        return true
    }

    #if canImport(UIKit)
    private typealias PlatformView = UIView
    #else
    private typealias PlatformView = NSView
    #endif

    private static func find<T: PlatformView>(_ type: T.Type, in view: PlatformView) -> T? {
        if let found = view as? T { return found }
        for child in view.subviews {
            if let found = find(type, in: child) { return found }
        }
        return nil
    }

    /// Lets SwiftUI draw until `done` holds, for up to two seconds. Returns whether it holds.
    func settle(until done: @MainActor () -> Bool) async -> Bool {
        for _ in 0..<200 {
            render()
            if done() { return true }
            try? await Task.sleep(for: .milliseconds(10))
        }
        return done()
    }

    /// Lets SwiftUI draw for a few passes, for a check that nothing more happens.
    func settle() async {
        for _ in 0..<10 {
            render()
            try? await Task.sleep(for: .milliseconds(10))
        }
    }

    /// Removes the hierarchy, so the window keeps no placement.
    func tearDown() async {
        state.ids = []
        await settle()
        #if canImport(UIKit)
        window.isHidden = true
        window.rootViewController = nil
        #else
        window.contentView = nil
        window.close()
        #endif
    }
}

/// Waits for an object to be released, letting the run loop turn, for up to two seconds.
@MainActor
func released(_ isReleased: @MainActor () -> Bool) async -> Bool {
    for _ in 0..<200 {
        if isReleased() { return true }
        try? await Task.sleep(for: .milliseconds(10))
    }
    return isReleased()
}
