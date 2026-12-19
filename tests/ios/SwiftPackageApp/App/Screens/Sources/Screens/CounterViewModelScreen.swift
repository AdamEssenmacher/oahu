import SwiftUI
import UIKit

/// The counter's screen, which the generated provider shows. It tells the view model when it appears, awaits a load
/// in its view's task, and awaits a refresh when it is pulled. The load takes a token, which is cancelled if the view
/// goes away while the load runs; the app's run exits before that can happen.
///
/// It also shows three of the package's resources, each loaded through `Bundle.module`: an image of an asset catalog,
/// a localized string and a plain file. It prints them before it tells the view model it appeared, and stops the app
/// instead when one is missing, so that the run passes only when the app holds the package's resource bundle. The
/// package's string catalog is not loaded: it is for `check-build.sh`'s merge of both simulator architectures.
struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        VStack {
            Text("Count: \(model.count)")
            Image("Dot", bundle: .module)
            Text(PackageResources.greeting)
            Text(PackageResources.note)
        }
        .onAppear {
            PackageResources.check()
            model.appeared()
        }
        .task { await model.load() }
        .refreshable { await model.refresh() }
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
        guard let image = UIImage(named: "Dot", in: .module, with: nil) else {
            fatalError("FAIL the package's image Dot is not in its bundle")
        }
        guard greeting == "Hello from the package" else { fatalError("FAIL the package's greeting is \(greeting)") }
        guard !note.isEmpty else { fatalError("FAIL the package's note.txt is not in its bundle") }
        print("Resources: image \(Int(image.size.width))x\(Int(image.size.height)), greeting \(greeting), note \(note)")
        fflush(stdout)
    }
}
