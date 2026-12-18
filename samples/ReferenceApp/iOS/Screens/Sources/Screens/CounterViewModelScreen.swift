import SwiftUI

struct CounterViewModelScreen: View {
    let model: CounterViewModel

    var body: some View {
        ViewThatFits(in: .vertical) {
            controls
            ScrollView { controls.padding(.vertical) }
        }
        .navigationTitle("Counter")
    }

    private var controls: some View {
        VStack(spacing: 24) {
            VStack(spacing: 8) {
                Text("Count").font(.headline)
                Text(String(model.count))
                    .font(.system(.largeTitle, design: .rounded, weight: .bold))
                    .monospacedDigit()
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel("Count")
            .accessibilityValue(String(model.count))
            .accessibilityIdentifier("counter.value")
            Button("Increment") { model.increment() }
                .buttonStyle(.borderedProminent)
                .controlSize(.large)
            Button("Reset") { model.reset() }
                .controlSize(.large)
                .buttonStyle(.bordered)
        }
        .fixedSize(horizontal: false, vertical: true)
    }
}
