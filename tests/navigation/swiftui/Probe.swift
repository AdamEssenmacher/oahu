import OahuRuntime
import OahuSwiftUI
import SwiftUI

private let resetProbe = CommandLine.arguments.contains("-reset")
private let identityProbe = resetProbe || CommandLine.arguments.contains("-swap")

private extension OahuKey {
    static let root = OahuKey("a")
    static let composed = OahuKey("\u{e9}")
    static let decomposed = OahuKey("e\u{301}")

    var name: String {
        if self == .composed { return "NFC" }
        if self == .decomposed { return "NFD" }
        return string
    }
}

private extension Array where Element == OahuKey {
    var names: String { map(\.name).joined() }
}

@MainActor
private enum Trace {
    static let name = resetProbe ? "reset" : identityProbe ? "swap" : "events"
    static let file = URL.documentsDirectory.appending(path: name + ".txt")
    static var lines = [String]()
    static let start = ProcessInfo.processInfo.systemUptime

    static func record(_ event: String) {
        let origin = start
        let elapsed = ProcessInfo.processInfo.systemUptime - origin
        lines.append(String(format: "%.3f %@", elapsed, event))
        try! lines.joined(separator: "\n").appending("\n").write(to: file, atomically: true, encoding: .utf8)
    }
}

private struct Visit: View {
    let key: OahuKey
    let label: String
    @State private var draft = "empty"

    var body: some View {
        VStack {
            Text(label)
                .font(.largeTitle)
                .accessibilityIdentifier("mounted-" + key.name)
            if identityProbe {
                Text(draft).accessibilityIdentifier("draft-" + key.name)
                Button("Edit") {
                    draft = "edited"
                    Trace.record("edit " + label)
                }
            }
        }
        .onAppear { Trace.record("appear \(label) \(draft)") }
        .onDisappear { Trace.record("disappear " + label) }
    }
}

@MainActor
@Observable
private final class Shell {
    struct Registration {
        let screen: OahuScreen
        let id: Int64
    }

    var path: [OahuKey] = []
    var ids: [OahuKey: Int64] = [:]
    var revision = 0
    var observations = 0
    var generation = 0
    var reassert = false
    var attachment = 0
    var rejected = false
    private var active: [OahuKey: Registration] = [:]

    init() {
        apply([])
    }

    func apply(_ keys: [OahuKey], remount: Bool = false, rebuild: Bool = false) {
        revision += 1
        let full = [OahuKey.root] + keys
        Trace.record("apply r\(revision) \(full.names)")
        for key in active.keys.sorted(by: { $0.name < $1.name }) {
            guard rebuild || !full.contains(key) || (remount && key == full.last) else { continue }
            let registration = active.removeValue(forKey: key)!
            OahuMounts.unregister(registration.id)
            registration.screen.close()
        }
        for key in full where active[key] == nil {
            generation += 1
            let label = key.name + String(generation)
            let screen = OahuScreen(onClose: { Trace.record("close " + label) }) {
                Visit(key: key, label: label)
            }
            let id = OahuMounts.register(screen)
            active[key] = Registration(screen: screen, id: id)
            // Keep retired numbers only so outgoing positions use their last ID.
            ids[key] = id
        }
        path = keys
    }

    var binding: Binding<[OahuKey]> {
        let source = attachment
        return Binding(get: { self.path }, set: { keys in
            guard source == self.attachment else {
                self.rejected = true
                Trace.record("detached setter a" + keys.names)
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
            apply([OahuKey("x"), OahuKey("y")])
        }
    }

    func observe(_ keys: [OahuKey]) {
        Trace.record("setter r\(revision) a\(keys.names)")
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
    @State private var detached: Binding<[OahuKey]>?

    var body: some Scene {
        WindowGroup {
            VStack {
                NavigationStack(path: shell.binding) {
                    page(.root)
                        .navigationDestination(for: OahuKey.self) { key in page(key) }
                }
                .id(shell.attachment)
                Text("r\(shell.revision) a\(shell.path.names) pops\(shell.observations)")
                    .accessibilityIdentifier("status")
                if identityProbe {
                    if shell.rejected {
                        Text("Ignored detached write").accessibilityIdentifier("detached")
                    }
                    HStack {
                        Button("NFC") { shell.apply([.composed]) }
                        Button("NFD") { shell.apply([.composed, .decomposed]) }
                        Button("Swap") { shell.apply([.composed, OahuKey("z")]) }
                        Button("Reset") {
                            detached = shell.binding
                            shell.attachment += 1
                            shell.apply([.composed, OahuKey("z")])
                        }
                        Button("Late") {
                            detached?.wrappedValue = [.composed]
                            detached = nil
                        }.disabled(detached == nil)
                    }
                } else {
                    gestureControls
                }
            }.padding(.bottom)
        }
    }

    @ViewBuilder private var gestureControls: some View {
        HStack {
            Button("ABC") { shell.apply([OahuKey("b"), OahuKey("c")]) }
            Button("AXY") { shell.apply([OahuKey("x"), OahuKey("y")]) }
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
    }

    private func page(_ key: OahuKey) -> some View {
        OahuMountView(id: shell.ids[key]!)
            .navigationTitle(key.name)
            .navigationBarTitleDisplayMode(.inline)
    }
}
