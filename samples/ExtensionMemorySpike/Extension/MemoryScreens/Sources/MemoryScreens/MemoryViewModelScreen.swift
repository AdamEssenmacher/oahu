import SwiftUI

struct MemoryViewModelScreen: View {
    let model: MemoryViewModel

    var body: some View {
        VStack(spacing: 20) {
            row("Footprint", model.footprint)
            row("Peak footprint", model.peak)
            row("Available", model.available)
            Button("Done") { model.done() }
                .buttonStyle(.borderedProminent)
        }
        .padding()
    }

    private func row(_ label: String, _ value: String) -> some View {
        VStack(spacing: 4) {
            Text(label).font(.headline)
            Text(value).font(.system(.title, design: .rounded, weight: .bold)).monospacedDigit()
        }
    }
}
