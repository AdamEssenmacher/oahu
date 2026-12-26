import OahuSwiftUI
import SwiftUI

struct ShareNoteViewModelScreen: View {
    @Bindable var model: ShareNoteViewModel

    var body: some View {
        NavigationStack {
            Form {
                Section("Shared link") {
                    Text(model.link).accessibilityIdentifier("share.link")
                }
                Section {
                    OahuSettled($model.note, id: ObjectIdentifier(model)) { text in
                        TextField("Note", text: text, axis: .vertical)
                            .accessibilityIdentifier("share.note")
                    }
                    OahuSettled($model.label, id: ObjectIdentifier(model)) { text in
                        TextField("Label", text: text)
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)
                    }
                    Text("Managed: \(model.label)").accessibilityIdentifier("share.managed")
                } footer: {
                    Text("A label takes letters only. This example doesn’t save the note.")
                }
            }
            .navigationTitle("Oahu note")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { model.done() }
                }
            }
        }
    }
}
