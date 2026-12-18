import SwiftUI

struct LoadsViewModelScreen: View {
    let model: LoadsViewModel
    @State private var showingPreview = false
    @State private var returns = 0

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 18) {
                Text("Hide the preview while both loads are running. Finish details to let preview cleanup complete.")
                    .foregroundStyle(.secondary)
                Text("Details: \(model.details.label)").accessibilityIdentifier("loads.details")
                Button("Finish details") { model.finishDetails() }
                    .disabled(model.details != .loading)
                Divider()
                Text("Preview: \(model.preview.label)").accessibilityIdentifier("loads.preview")
                Text("Preview calls returned: \(returns)").accessibilityIdentifier("loads.returns")
                Button(showingPreview ? "Hide preview" : "Show preview") {
                    showingPreview.toggle()
                }
                .disabled(!showingPreview && (model.preview == .cleaningUp || model.preview == .loading))
                if showingPreview {
                    VStack(alignment: .leading, spacing: 12) {
                        if model.preview == .loaded {
                            Label("Coastal trail", systemImage: "mountain.2")
                        } else {
                            Button("Finish preview") { model.finishPreview() }
                        }
                    }
                    .task {
                        await model.loadPreview()
                        returns += 1
                    }
                }
            }
            .buttonStyle(.bordered)
            .padding()
        }
        .navigationTitle("View cancellation")
        .task { await model.loadDetails() }
    }
}

private extension LoadPhase {
    var label: String {
        switch self {
        case .idle: "Idle"
        case .loading: "Loading"
        case .cleaningUp: "Cleaning up"
        case .cancelled: "Cancelled"
        case .loaded: "Loaded"
        }
    }
}
