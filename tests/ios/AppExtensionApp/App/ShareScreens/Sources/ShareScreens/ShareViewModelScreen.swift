import SwiftUI

/// The app's screen of the extension's contract, in a package whose module is the extension's.
struct ShareViewModelScreen: View {
    let model: ShareViewModel

    var body: some View {
        Text("App: \(model.count)")
    }
}
