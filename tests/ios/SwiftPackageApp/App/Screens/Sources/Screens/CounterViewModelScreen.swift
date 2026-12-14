import SwiftUI

/// The counter's screen, which the generated provider shows. It tells the view model when it appears, and awaits a
/// refresh when it is pulled.
struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        Text("Count: \(model.count)")
            .onAppear { model.appeared() }
            .refreshable { await model.refresh() }
    }
}
