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

final class Probe: UIResponder, UIWindowSceneDelegate, UINavigationControllerDelegate {
    var window: UIWindow?
    private let navigation = UINavigationController()
    private var screens: [String: OahuScreen] = [:]
    private var revision = 0
    private var target = ""
    private var guarded = false
    private var replaceDuringPop: String?
    private var installing = false
    private var queueNext = false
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
                ForEach(["axy", "aby"], id: \.self) { [weak self] path in
                    Button("Next pop → \(path)") { [weak self] in
                        self?.queueNext = false
                        self?.replaceDuringPop = path
                        self?.log("armed \(path)")
                    }
                }
                Button("Queue aby") { [weak self] in
                    self?.queueNext = true
                    self?.replaceDuringPop = "aby"
                    self?.log("armed queue")
                }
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
        log("returned")
    }

    // Simulate guarding b even when c is above it. Disable native shortcuts through the stack.
    private func toggleGuard() {
        guarded.toggle()
        let item = navigation.topViewController!.navigationItem
        item.hidesBackButton = guarded
        item.leftBarButtonItem = guarded
            ? UIBarButtonItem(title: "Request Back", primaryAction: UIAction { [weak self] _ in
                self?.log("request denied")
            }) : nil
        navigation.interactivePopGestureRecognizer?.isEnabled = !guarded
        if #available(iOS 26, *) {
            navigation.interactiveContentPopGestureRecognizer?.isEnabled = !guarded
        }
        log("guard \(guarded)")
    }

    func navigationController(_ nav: UINavigationController, willShow page: UIViewController, animated: Bool) {
        let transition = nav.transitionCoordinator
        log("willShow \(page.title!) interactive=\(transition?.isInteractive == true)")
        transition?.notifyWhenInteractionChanges { [weak self] context in
            self?.log("interaction cancelled=\(context.isCancelled)")
        }
        transition?.animate(alongsideTransition: nil) { [weak self] context in
            guard let self else { return }
            log("completion cancelled=\(context.isCancelled)")
            if let pending {
                self.pending = nil
                Task {
                    log("drain")
                    apply(pending, animated: false)
                    log(keys == pending ? "matched" : "diverged")
                }
            }
        }
        if transition?.isInteractive == true, let replacement = replaceDuringPop {
            replaceDuringPop = nil
            Task {
                log("replacement while interactive=\(navigation.transitionCoordinator?.isInteractive == true)")
                if queueNext, navigation.transitionCoordinator?.isInteractive == true {
                    pending = replacement
                    log("queued \(replacement)")
                } else {
                    apply(replacement, animated: false)
                }
            }
        }
    }

    func navigationController(_ nav: UINavigationController, didShow page: UIViewController, animated: Bool) {
        log("didShow \(page.title!)")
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
