import AppKit

/// Types into SwiftUI's text controls by posting key events to itself, checks what each shows and what its model
/// holds, prints a line per case, and exits. README.md states what the cases check and the arguments.
@main
@MainActor
enum TextEditingApp {
    static let arguments = Arguments(CommandLine.arguments.dropFirst())
    private static let delegate = Delegate()
    /// Keeps macOS from slowing the timers of an app that shows nothing and is not active.
    private static let activity = ProcessInfo.processInfo.beginActivity(
        options: [.userInitiated, .latencyCritical], reason: "Typing into text controls")

    static func main() {
        _ = activity
        let app = Application.shared
        // No Dock icon and no menu bar.
        app.setActivationPolicy(.accessory)
        app.delegate = delegate
        app.run()
    }

    /// Prints a line at once, so that a run that is killed has printed it.
    static func print(_ line: String) {
        FileHandle.standardOutput.write(Data((line + "\n").utf8))
    }
}

/// Sends a key event to the window it names when the app has no key window, as when it is not active: `NSApplication`
/// sends key events to the key window alone, and drops them without one (measured on macOS 27.2). From the window's
/// `sendEvent` on, a key takes the same way in both cases.
final class Application: NSApplication {
    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown, keyWindow == nil, let window = event.window {
            window.sendEvent(event)
        } else {
            super.sendEvent(event)
        }
    }
}

struct Arguments {
    var active = false
    var measures = false
    var lists = false
    /// The starts of the names of the cases to run; all cases if empty.
    var names: [String] = []
    var unknown: [String] = []

    init(_ arguments: some Sequence<String>) {
        var rest = Array(arguments)[...]
        while let argument = rest.popFirst() {
            switch argument {
            case "--active": active = true
            case "--measure": measures = true
            case "--list": lists = true
            // An argument for AppKit, as `run-smoke.sh` passes one, with its value.
            case _ where argument.hasPrefix("-") && !argument.hasPrefix("--"): _ = rest.popFirst()
            case _ where argument.hasPrefix("-"): unknown.append(argument)
            default: names.append(argument)
            }
        }
    }
}

@MainActor
final class Delegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        Task {
            let passed = await Self.run(TextEditingApp.arguments)
            exit(passed ? 0 : 1)
        }
    }

    private static func run(_ arguments: Arguments) async -> Bool {
        let print = TextEditingApp.print
        guard arguments.unknown.isEmpty else {
            print("FAIL unknown arguments: \(arguments.unknown.joined(separator: " "))")
            return false
        }
        if arguments.lists {
            for test in Cases.all { print("\(test.name) (\(test.promise))") }
            return true
        }
        print("\(ProcessInfo.processInfo.operatingSystemVersionString), \(arguments.active ? "active" : "not active")")
        Reports.shared.start()
        if arguments.active {
            guard await activate() else {
                print("FAIL the app did not become active within \(Session.patience)")
                return false
            }
        }
        if arguments.measures {
            await Measurements.print(active: arguments.active)
            return true
        }
        return await runCases(arguments)
    }

    private static func activate() async -> Bool {
        NSApp.activate(ignoringOtherApps: true)
        let deadline = ContinuousClock.now + Session.patience
        while !NSApp.isActive, ContinuousClock.now < deadline { try? await Task.sleep(for: .milliseconds(20)) }
        return NSApp.isActive
    }

    /// The run stops there: each failed case can wait for `Session.patience`, and the runner's time is limited.
    private static let mostFailures = 10

    private static func runCases(_ arguments: Arguments) async -> Bool {
        let print = TextEditingApp.print
        for name in arguments.names where !Cases.all.contains(where: { $0.name.hasPrefix(name) }) {
            print("FAIL no case is named \(name)")
            return false
        }
        let cases = Cases.all.filter { test in
            arguments.names.isEmpty || arguments.names.contains { test.name.hasPrefix($0) }
        }
        var failed = 0
        var differing = 0
        let start = ContinuousClock.now
        for test in cases {
            if failed == mostFailures {
                print("FAIL stopped before \(test.name): \(failed) cases failed.")
                return false
            }
            // Another app in front takes the keyboard, and the window is key no more: what follows would be about that.
            if arguments.active, !NSApp.isActive {
                print("FAIL the app is no longer active, before \(test.name)")
                return false
            }
            let caseStart = ContinuousClock.now
            do {
                try await test.body(arguments.active)
                print("PASS \(test.name) (\(test.promise)) \(milliseconds(since: caseStart)) ms")
            } catch {
                if test.expected { failed += 1 } else { differing += 1 }
                let found = (error as? Failure)?.message ?? "\(error)"
                print("\(test.expected ? "FAIL" : "DIFFERS") \(test.name) (\(test.promise)): \(found)")
                for line in Trace.shared.lines { print("    \(line)") }
            }
        }
        print("\(cases.count - failed - differing) of \(cases.count) cases passed in \(milliseconds(since: start)) ms.")
        if failed == 0 { print("PASS macOS text editing") }
        return failed == 0
    }

    private static func milliseconds(since start: ContinuousClock.Instant) -> Int {
        Int((ContinuousClock.now - start) / .milliseconds(1))
    }
}
