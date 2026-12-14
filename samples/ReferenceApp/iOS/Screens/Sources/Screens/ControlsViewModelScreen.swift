import SwiftUI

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
                    Picker("Frequency", selection: $model.frequency) {
                        Text("Daily").tag(Delivery.daily)
                        Text("Weekly").tag(Delivery.weekly)
                    }
                    .pickerStyle(.segmented)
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
