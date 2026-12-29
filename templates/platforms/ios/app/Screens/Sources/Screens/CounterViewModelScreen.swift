import SwiftUI

struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        VStack(spacing: 24) {
            Text("Count").font(.headline)
            Text(String(model.count))
                .font(.largeTitle.bold())
                .monospacedDigit()
                .accessibilityIdentifier("counter.value")
            Button("Increment") { model.increment() }
                .buttonStyle(.borderedProminent)
            Button("Reset") { model.reset() }
                .buttonStyle(.bordered)
        }
        .controlSize(.large)
    }
}

#if DEBUG && OAHU_PREVIEWS
#Preview("After one increment") {
    CounterViewModelScreen(model: CounterViewModelPreviews.incremented.model())
}
#endif
