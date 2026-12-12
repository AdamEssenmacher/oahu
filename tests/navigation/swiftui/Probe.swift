import OahuSwiftUI
import SwiftUI

@MainActor
private enum Trace {
    static let file = URL.documentsDirectory.appending(path: "events.txt")
    static var lines = [String]()
    static let start = ProcessInfo.processInfo.systemUptime

    static func record(_ event: String) {
        let origin = start
        let elapsed = ProcessInfo.processInfo.systemUptime - origin
        lines.append(String(format: "%.3f %@", elapsed, event))
        try! lines.joined(separator: "\n").appending("\n").write(to: file, atomically: true, encoding: .utf8)
    }
}

@MainActor
@Observable
private final class Shell {
    struct Registration {
        let screen: OahuScreen
        let id: Int64
    }

    var path: [String] = []
    var ids: [String: Int64] = [:]
    var revision = 0
    var observations = 0
    var generation = 0
    var reassert = false
    var attachment = 0
    private var active: [String: Registration] = [:]

    init() {
        apply([])
    }

    func apply(_ keys: [String], remount: Bool = false, rebuild: Bool = false) {
        revision += 1
        let full = ["a"] + keys
        Trace.record("apply r\(revision) \(full.joined())")
        for key in active.keys.sorted() where rebuild || !full.contains(key) || (remount && key == full.last) {
            let registration = active.removeValue(forKey: key)!
            OahuMounts.unregister(registration.id)
            registration.screen.close()
        }
        for key in full where active[key] == nil {
            generation += 1
            let label = key + String(generation)
            let screen = OahuScreen(onClose: { Trace.record("close " + label) }) {
                Text(label)
                    .font(.largeTitle)
                    .accessibilityIdentifier("mounted-" + key)
                    .onAppear { Trace.record("appear " + label) }
                    .onDisappear { Trace.record("disappear " + label) }
            }
            let id = OahuMounts.register(screen)
            active[key] = Registration(screen: screen, id: id)
            // Keep retired numbers only so outgoing positions use their last ID.
            ids[key] = id
        }
        path = keys
    }

    var binding: Binding<[String]> {
        let source = attachment
        return Binding(get: { self.path }, set: { keys in
            guard source == self.attachment else {
                Trace.record("detached setter a" + keys.joined())
                return
            }
            self.observe(keys)
        })
    }

    func scheduleReplacement(detach: Bool) {
        Trace.record("race armed, detach=\(detach)")
        Task {
            try? await Task.sleep(for: .seconds(1.5))
            if detach { attachment += 1 }
            apply(["x", "y"])
        }
    }

    func observe(_ keys: [String]) {
        Trace.record("setter r\(revision) a\(keys.joined())")
        guard keys != path else { return }
        observations += 1
        // Model the synchronous publication a coordinator can make before returning.
        if !reassert && path.starts(with: keys) {
            apply(keys)
        } else {
            apply(path)
        }
        reassert = false
        Trace.record("return r\(revision)")
    }
}

@main
private struct Probe: App {
    @State private var shell = Shell()

    var body: some Scene {
        WindowGroup {
            VStack {
                NavigationStack(path: shell.binding) {
                    page("a")
                        .navigationDestination(for: String.self) { key in page(key) }
                }
                .id(shell.attachment)
                Text("r\(shell.revision) a\(shell.path.joined()) pops\(shell.observations)")
                    .accessibilityIdentifier("status")
                HStack {
                    Button("ABC") { shell.apply(["b", "c"]) }
                    Button("AXY") { shell.apply(["x", "y"]) }
                    Button("Pop") {
                        withAnimation { shell.apply(Array(shell.path.dropLast())) }
                    }
                    Button("Remount") { shell.apply(shell.path, remount: true) }
                }
                HStack {
                    Button("Rebuild") {
                        shell.attachment += 1
                        shell.apply(shell.path, rebuild: true)
                    }
                    Button("Reassert") {
                        shell.reassert = true
                        Trace.record("reassert armed")
                    }
                    Button("Race") { shell.scheduleReplacement(detach: false) }
                    Button("Detach") { shell.scheduleReplacement(detach: true) }
                }
            }.padding(.bottom)
        }
    }

    private func page(_ key: String) -> some View {
        OahuMountView(id: shell.ids[key]!)
            .navigationTitle(key)
            .navigationBarTitleDisplayMode(.inline)
    }
}
