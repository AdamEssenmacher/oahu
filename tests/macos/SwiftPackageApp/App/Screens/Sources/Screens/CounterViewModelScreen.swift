import AppKit
import SwiftUI

/// The counter's screen, which the generated provider shows. It tells the view model when it appears, awaits a load
/// in its view's task, and awaits a refresh when its button is pressed. The app's run exits as the screen appears, so
/// it presses nothing, and the two awaited calls are here for the build to compile.
///
/// It also shows three of the package's resources, each loaded through `Bundle.module`: an image of an asset catalog,
/// a localized string and a plain file. It prints them before it tells the view model it appeared, and ends the app
/// instead when one is missing, so that the run passes only when the app holds the package's resource bundle. The
/// resources are the iOS app's, whose folder `Resources` links to; its string catalog is not loaded here.
struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        VStack {
            Text("Count: \(model.count)")
            Image("Dot", bundle: .module)
            Text(PackageResources.greeting)
            Text(PackageResources.note)
            Button("Refresh") { Task { await model.refresh() } }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear {
            PackageResources.check()
            model.appeared()
        }
        .task { await model.load() }
    }
}

/// The package's resources, read from its bundle.
enum PackageResources {
    static var greeting: String { String(localized: "greeting", bundle: .module) }

    static var note: String {
        guard let url = Bundle.module.url(forResource: "note", withExtension: "txt"),
              let text = try? String(contentsOf: url, encoding: .utf8) else { return "" }
        return text.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    static func check() {
        guard let image = Bundle.module.image(forResource: "Dot") else { fail("the package's image Dot is not in its bundle") }
        guard greeting == "Hello from the package" else { fail("the package's greeting is \(greeting)") }
        guard !note.isEmpty else { fail("the package's note.txt is not in its bundle") }
        print("Resources: image \(Int(image.size.width))x\(Int(image.size.height)), greeting \(greeting), note \(note)")
        fflush(stdout)
    }

    /// Prints the line the runner fails at and aborts. `fatalError` would trap, which does not end a .NET app on
    /// Apple silicon, and the runner would wait for its time limit.
    private static func fail(_ reason: String) -> Never {
        print("FAIL \(reason)")
        fflush(stdout)
        abort()
    }
}
