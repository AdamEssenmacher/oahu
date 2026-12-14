import SwiftUI

/// The counter's screen, which the generated provider shows. It tells the view model when it appears, awaits a load
/// while the view is shown, which cancels the load's token when the view goes away, and awaits a refresh when it is
/// pulled.
struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        Text("Count: \(model.count)")
            .onAppear { model.appeared() }
            .task { await model.load() }
            .refreshable { await model.refresh() }
    }
}
