import SwiftUI

/// The benchmark's screen, which the generated provider shows. It reads none of the model's streams, so nothing the
/// run changes redraws it, and runs the driver once it appears.
struct SeamBenchViewModelScreen: View {
    let model: SeamBenchViewModel
    @State private var progress = "Starting"

    var body: some View {
        Text(progress)
            .task { await Driver.run(model: model) { progress = $0 } }
    }
}
