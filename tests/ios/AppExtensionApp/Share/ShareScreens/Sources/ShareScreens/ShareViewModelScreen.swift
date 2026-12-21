import SwiftUI

/// The extension's screen, which the generated provider shows.
struct ShareViewModelScreen: View {
    let model: ShareViewModel

    var body: some View {
        Text("Count: \(model.count)")
    }
}
