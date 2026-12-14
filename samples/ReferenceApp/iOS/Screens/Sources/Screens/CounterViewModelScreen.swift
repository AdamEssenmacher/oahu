import SwiftUI

struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        NavigationStack {
            VStack(spacing: 24) {
                Text("Count")
                    .font(.headline)
                    .foregroundStyle(.secondary)
                Text(String(model.count))
                    .font(.system(.largeTitle, design: .rounded, weight: .bold))
                    .monospacedDigit()
                    .accessibilityIdentifier("counter.value")
                Button("Increment") { model.increment() }
                    .buttonStyle(.borderedProminent)
                    .controlSize(.large)
                Button("Reset") { model.reset() }
            }
            .navigationTitle("Counter")
        }
    }
}
