import SwiftUI

/// The counter's screen, which the generated provider shows. It tells the view model when it appears, awaits a load
/// in its view's task, and awaits a refresh when it is pulled. The load takes a token, which is cancelled if the view
/// goes away while the load runs; the app's run exits before that can happen.
struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        Text("Count: \(model.count)")
            .onAppear { model.appeared() }
            .task { await model.load() }
            .refreshable { await model.refresh() }
    }
}
