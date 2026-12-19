import SwiftUI

#if DEBUG && OAHU_PREVIEWS
#Preview("Weekly alerts") {
    let model = ControlsViewModelPreviews.weeklyAlerts.model()

    NavigationStack {
        ControlsViewModelScreen(model: model)
    }
}
#endif

struct ControlsViewModelScreen: View {
    @Bindable var model: ControlsViewModel

    var body: some View {
        Form {
            Section {
                Toggle("Alerts", isOn: $model.enabled)
                if !model.allowed {
                    Button("Allow alerts") { model.grant() }
                }
            } footer: {
                Text("This example simulates permission. Try turning alerts on before granting it.")
            }

            if model.enabled {
                Section("Delivery") {
                    AdaptivePicker(title: "Frequency", selection: $model.frequency, choices: [
                        ("Daily", .daily), ("Weekly", .weekly),
                    ])
                    Stepper("Plays: \(model.repeats)", value: $model.repeats, in: 1...5)
                }

                Section("Volume") {
                    Slider(value: $model.volume, in: 0...model.limit)
                        .accessibilityLabel("Volume")
                        .accessibilityValue("\(Int(model.volume)) percent")
                    LabeledContent("Maximum", value: "\(Int(model.limit))%")
                    Button("Lower maximum to 30%") { model.lowerLimit() }
                        .disabled(model.limit == 30)
                }
            }

            Section("Summary") {
                Text(model.summary).accessibilityIdentifier("controls.summary")
                Button("Reset") { model.reset() }
            }
        }
        .navigationTitle("Dependent controls")
        .navigationBarTitleDisplayMode(.inline)
    }
}
