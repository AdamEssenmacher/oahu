import SwiftUI
import UIKit

@main
final class App: UIResponder, UIApplicationDelegate {
    func application(
        _ application: UIApplication, configurationForConnecting session: UISceneSession,
        options: UIScene.ConnectionOptions
    ) -> UISceneConfiguration {
        let configuration = UISceneConfiguration(name: nil, sessionRole: session.role)
        configuration.delegateClass = Probe.self
        return configuration
    }
}

// Use explicit exits while a buried visit is guarded. The direct accessibility button
// exercises the override independently of VoiceOver's choice of escape responder.
final class ProbeNavigation: UINavigationController {
    var request: ((String) -> Void)?

    override var keyCommands: [UIKeyCommand]? {
        guard request != nil else { return super.keyCommands }
        return [
            UIKeyCommand(input: UIKeyCommand.inputEscape, modifierFlags: [], action: #selector(back)),
            UIKeyCommand(input: "[", modifierFlags: .command, action: #selector(back))
        ]
    }

    @objc private func back() {
        request?("keyboard")
    }

    override func accessibilityPerformEscape() -> Bool {
        guard let request else { return super.accessibilityPerformEscape() }
        request("accessibility")
        return true
    }
}

// Compare replacing the navigation item with hiding the whole native bar.
final class GuardControl: ObservableObject {
    @Published var active = false
}

struct BackControl: View {
    @ObservedObject var control: GuardControl
    let back: () -> Void

    var body: some View {
        if control.active { Button("Request Back", action: back) }
    }
}

final class Probe: UIResponder, UIWindowSceneDelegate, UINavigationControllerDelegate {
    var window: UIWindow?
    private var navigation = ProbeNavigation()
    private var screens: [String: OahuScreen] = [:]
    private var revision = 0
    private var target = ""
    private var guarded = false
    private let guardControl = GuardControl()
    private let itemOnly = ProcessInfo.processInfo.arguments.contains("--item-only")
    private enum Race: String, CaseIterable {
        case immediate = "Next pop → axy"
        case prefix = "Next pop → aby"
        case queue = "Queue aby"
        case twice = "Queue aby then axz"
        case detach = "Detach before drain"
    }
    private var armed: Race?
    private var installing = false
    private var detachBeforeDrain = false
    private var pending: String?
    private let trace = URL.documentsDirectory.appending(path: "trace.txt")
    private var lines = ""

    private var keys: String { navigation.viewControllers.compactMap(\.title).joined() }

    private func log(_ event: String) {
        let line = "r\(revision) target=\(target) actual=\(keys) \(event)"
        print(line)
        lines += line + "\n"
        try! lines.write(to: trace, atomically: true, encoding: .utf8)
    }

    func scene(_ scene: UIScene, willConnectTo session: UISceneSession, options: UIScene.ConnectionOptions) {
        let window = UIWindow(windowScene: scene as! UIWindowScene)
        self.window = window
        window.rootViewController = navigation
        navigation.delegate = self
        apply("abc", animated: false)
        window.makeKeyAndVisible()
        Task {
            // Space the scripted exercises apart. Delays are never used as evidence of adoption.
            for path in ["axc", "abc", "axy", "ax", "abc"] {
                try! await Task.sleep(for: .seconds(1))
                apply(path)
            }
            try! await Task.sleep(for: .seconds(1))
            log("ready")
        }
    }

    private func controller(_ key: String) -> UIViewController {
        if let existing = navigation.viewControllers.first(where: { $0.title == key }) {
            return existing
        }
        let screen = OahuScreen(onClose: { [weak self] in self?.log("close \(key)") }) {
            VStack(spacing: 24) {
                Text("Mounted \(key)").font(.largeTitle)
                    .onDisappear { [weak self] in self?.log("disappear \(key)") }
                Button("Reset abc") { [weak self] in self?.apply("abc", animated: false) }
                Button("Toggle guard") { [weak self] in self?.toggleGuard() }
                Button("Invoke accessibility escape") { [weak self] in
                    guard let self, guarded else { return }
                    _ = navigation.accessibilityPerformEscape()
                }
                ForEach(Race.allCases, id: \.self) { [weak self] race in
                    Button(race.rawValue) { [weak self] in
                        self?.armed = race
                        self?.log("armed \(race.rawValue)")
                    }
                }
            }
            .safeAreaInset(edge: .top) {
                BackControl(control: guardControl) { [weak self] in self?.requestBack("button") }
            }
        }
        screens[key] = screen
        let id = OahuMounts.register(screen)
        let page = UIHostingController(rootView: OahuMountView(id: id))
        page.title = key
        return page
    }

    private func apply(_ path: String, animated: Bool = true) {
        revision += 1
        target = path
        log("apply")
        if keys != path {
            installing = true
            navigation.setViewControllers(path.map { controller(String($0)) }, animated: animated)
            installing = false
        }
        for old in screens.keys.sorted() where !path.contains(old) {
            screens.removeValue(forKey: old)?.close()
        }
        if guarded { configureBack() }
        log("returned")
    }

    private func toggleGuard() {
        guarded.toggle()
        configureBack()
        log("guard \(guarded)")
    }

    // Guard b. Replace the stock menu on every non-root page so a jump past b is
    // unavailable even when c is topmost. A single step from c to b remains legal.
    private func configureBack() {
        let active = guarded && target.contains("b")
        if active {
            navigation.request = { [weak self] in self?.requestBack($0) }
        } else {
            navigation.request = nil
        }
        if !itemOnly {
            navigation.setNavigationBarHidden(active, animated: false)
            if guardControl.active != active { guardControl.active = active }
        }
        for page in navigation.viewControllers.dropFirst() where itemOnly {
            let item = page.navigationItem
            item.hidesBackButton = active
            item.leftBarButtonItem = active
                ? UIBarButtonItem(title: "Request Back", primaryAction: UIAction { [weak self] _ in
                    self?.requestBack("button")
                }) : nil
        }
        navigation.interactivePopGestureRecognizer?.isEnabled = !active
        if #available(iOS 26, *) {
            navigation.interactiveContentPopGestureRecognizer?.isEnabled = !active
        }
    }

    private func requestBack(_ source: String) {
        guard keys == target, target.count > 1 else { return }
        if target.last == "b" {
            log("\(source) request denied")
        } else {
            log("\(source) request accepted")
            apply(String(target.dropLast()), animated: false)
        }
    }

    private func detach() {
        log("detach")
        navigation.delegate = nil
        navigation.request = nil
        for old in screens.keys.sorted() { screens.removeValue(forKey: old)?.close() }
        navigation = ProbeNavigation()
        navigation.delegate = self
        window?.rootViewController = navigation
        apply("axz", animated: false)
    }

    private func compete(_ race: Race, on origin: UINavigationController) {
        guard origin === navigation else { return }
        let interactive = origin.transitionCoordinator?.isInteractive == true
        log("replacement while interactive=\(interactive)")
        guard interactive else { return }
        switch race {
        case .immediate, .prefix:
            apply(race == .immediate ? "axy" : "aby", animated: false)
        case .queue, .twice, .detach:
            detachBeforeDrain = race == .detach
            pending = "aby"
            log("queued aby")
            if race == .twice {
                Task {
                    guard origin === navigation, pending != nil else {
                        log("missed second update")
                        return
                    }
                    pending = "axz"
                    log("supersede aby with axz")
                }
            }
        }
    }

    func navigationController(_ nav: UINavigationController, willShow page: UIViewController, animated: Bool) {
        let transition = nav.transitionCoordinator
        log("willShow \(page.title!) interactive=\(transition?.isInteractive == true)")
        transition?.notifyWhenInteractionChanges { [weak self] context in
            self?.log("interaction cancelled=\(context.isCancelled)")
        }
        transition?.animate(alongsideTransition: nil) { [weak self] context in
            guard let self, nav === navigation else { return }
            log("completion cancelled=\(context.isCancelled)")
            if let pending {
                self.pending = nil
                Task {
                    guard nav === navigation else {
                        log("discard detached drain")
                        return
                    }
                    log("drain")
                    apply(pending, animated: false)
                    log(keys == pending ? "matched" : "diverged")
                }
                if detachBeforeDrain {
                    detachBeforeDrain = false
                    detach()
                }
            }
        }
        if transition?.isInteractive == true, let race = armed {
            armed = nil
            Task { compete(race, on: nav) }
        }
    }

    func navigationController(_ nav: UINavigationController, didShow page: UIViewController, animated: Bool) {
        guard nav === navigation else { return }
        if guarded { configureBack() }
        log("didShow \(page.title!)")
        if guarded && target.contains("b") && !keys.contains("b") {
            log("guard bypassed")
        }
        if !keys.isEmpty && keys != target && target.hasPrefix(keys) {
            // A callback can belong to an interrupted pop even with the latest revision
            // and a valid prefix. Log what the naive rule would have accepted.
            guard !installing else {
                log("suppressed nested prefix")
                return
            }
            // Model a synchronous coordinator response inside the callback.
            log("observe")
            if pending != nil {
                // Record the old observation. The simulated owner already chose a replacement.
                log("superseded")
            } else {
                apply(keys, animated: false)
            }
            log("observe returned")
        }
    }
}
