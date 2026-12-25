import Foundation
import os
import SwiftUI

/// The process's mount registry: issues each mounted screen a positive ID and resolves it for ``OahuMountView``.
///
/// The .NET host registers a screen's handle and passes the ID it returns to the app, which draws
/// `OahuMountView(id:)`; when the screen's close is requested, the host unregisters the ID and then closes the handle.
/// An ID is never issued again within the process. IDs start at a random point in each process, so an ID kept from an
/// earlier process resolves to no screen: do not persist one. Unregistering stops a new placement from resolving the
/// ID; a placement that already resolved it keeps what it resolved, so an outgoing destination can finish its exit.
///
/// Call it on the main thread. A call on another thread, and any other broken rule below, ends the process with a
/// message that names the rule: nothing can be thrown across to .NET.
///
/// The Objective-C names are fixed, because the .NET host binds them: class `OAHUMounts`, class methods
/// `registerScreen:` and `unregisterMount:`.
@objc(OAHUMounts)
public final class OahuMounts: NSObject {
    // Start each process at a random point, as on Android.
    @MainActor private static var lastID = Int64.random(in: 0..<(1 << 62))
    @MainActor private static var entries: [Int64: AnyView] = [:]

    private override init() {}

    /// Registers a screen and returns its new ID.
    ///
    /// The handle must be an ``OahuScreen`` that is not closed and has not been presented before.
    @objc(registerScreen:)
    public static func register(_ handle: OahuScreenHandle) -> Int64 {
        // The closure runs only on the main thread, synchronously, where the caller already is.
        nonisolated(unsafe) let handle = handle
        return onMainThread("Register a mount on the main thread.") { registerOnMain(handle) }
    }

    /// Removes the ID, so that no new placement resolves it. An ID that is not registered is ignored.
    ///
    /// Unregistering does not close the screen: the host closes the handle next.
    @objc(unregisterMount:)
    public static func unregister(_ id: Int64) {
        onMainThread("Unregister a mount on the main thread.") { remove(id) }
    }

    /// Whether a new placement can resolve this ID right now. Check again after deferring a placement.
    /// This does not reserve the registration or tell whether an existing placement is still drawing.
    @MainActor public static func isRegistered(_ id: Int64) -> Bool {
        entries[id] != nil
    }

    @MainActor private static func registerOnMain(_ handle: OahuScreenHandle) -> Int64 {
        guard let screen = handle as? OahuScreen else {
            endProcess("The screen handle is not an OahuScreen, so it has no SwiftUI content to mount.")
        }
        guard lastID < Int64.max else { endProcess("No mount IDs remain.") }
        lastID += 1
        let id = lastID
        entries[id] = screen.claimMount(id)
        return id
    }

    @MainActor static func remove(_ id: Int64) {
        // The entry may be the last owner of the screen's content. It is let go once the dictionary's mutation has
        // ended, so a deinitializer it runs can register or unregister another mount.
        let removed = entries.removeValue(forKey: id)
        withExtendedLifetime(removed) {}
    }

    /// The content registered under `id`, or nil when the ID is not registered, never or no longer.
    @MainActor static func resolve(_ id: Int64) -> AnyView? {
        entries[id]
    }

    private static let log = Logger(subsystem: "com.adamessenmacher.oahu", category: "mount")

    /// The IDs a new placement found not registered that the log has named.
    @MainActor static var unresolved = LoggedIDs()

    /// Where a warning goes: the unified log, unless a test replaces it.
    @MainActor static var warn: (String) -> Void = { log.warning("\($0, privacy: .public)") }

    /// Names `id` in the unified log, the first time a new placement finds it not registered.
    @MainActor static func reportUnresolved(_ id: Int64) {
        if unresolved.insert(id) {
            warn(unresolvedMessage(id))
        }
    }

    /// The line the log gets for an ID that a new placement found not registered.
    static func unresolvedMessage(_ id: Int64) -> String {
        "No screen is registered under mount ID \(id), so the mount view draws nothing. Either the screen's close was "
            + "requested, which unregisters its ID, or this process never issued the ID, as with one kept from an "
            + "earlier process."
    }
}

/// IDs already named in the log, so that each is named once. It holds at most ``capacity``: when it is full, the next
/// ID empties it first, so an ID can be named again after that many others.
struct LoggedIDs {
    static let capacity = 64
    private(set) var ids: Set<Int64> = []

    /// Records `id` and returns whether it is new.
    mutating func insert(_ id: Int64) -> Bool {
        guard !ids.contains(id) else { return false }
        if ids.count == Self.capacity { ids.removeAll() }
        ids.insert(id)
        return true
    }
}
