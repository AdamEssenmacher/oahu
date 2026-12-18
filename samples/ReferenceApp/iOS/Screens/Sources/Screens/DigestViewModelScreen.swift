import OahuSwiftUI
import SwiftUI

struct DigestViewModelScreen: View {
    @Bindable var model: DigestViewModel

    var body: some View {
        Form {
            Section("Delivery") {
                Toggle("Daily digest", isOn: $model.daily)
                Text(model.summary)
                Button("Save frequency") { model.save() }
                    .disabled(!model.canSave)
            }
            Section("Current devices") {
                ForEach(model.devices) { device in
                    Text(device.name)
                }
            }
        }
    }
}

// Keep the example controls outside the form a consumer would reuse.
struct DigestDemo: View {
    let gallery: GalleryViewModel

    var body: some View {
        OahuMountView(id: gallery.digestId)
            .navigationTitle("Digest settings")
            .navigationBarTitleDisplayMode(.inline)
            .safeAreaInset(edge: .bottom) {
                VStack(alignment: .leading, spacing: 12) {
                    Text("Changes from outside the form").font(.headline)
                    Button("Apply preset") { gallery.applyPreset() }
                    if !gallery.previousDevices.isEmpty {
                        Button("Update previous devices") { gallery.updatePreviousDevices() }
                        Text("Previous: \(gallery.previousDevices)")
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .accessibilityIdentifier("digest.previous")
                    }
                    Button("Update current devices") { gallery.updateCurrentDevices() }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding()
                .background(.bar)
            }
    }
}
