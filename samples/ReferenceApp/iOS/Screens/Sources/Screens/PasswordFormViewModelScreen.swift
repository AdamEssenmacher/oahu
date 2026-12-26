import OahuSwiftUI
import SwiftUI

struct PasswordFormViewModelScreen: View {
    @Bindable var model: PasswordFormViewModel
    @State private var revealed = false
    @FocusState private var focus: Field?

    private enum Field { case password, confirmation }

    var body: some View {
        Form {
            Section {
                OahuSettled($model.password, id: ObjectIdentifier(model)) { text in
                    Group {
                        if revealed {
                            TextField("Password", text: text)
                                .autocorrectionDisabled()
                                .textInputAutocapitalization(.never)
                        } else {
                            SecureField("Password", text: text)
                        }
                    }
                    .focused($focus, equals: .password)
                    .submitLabel(.next)
                    .onSubmit { focus = .confirmation }
                }
                OahuSettled($model.confirmation, id: ObjectIdentifier(model)) { text in
                    SecureField("Confirm", text: text)
                        .accessibilityLabel("Confirm password")
                        .focused($focus, equals: .confirmation)
                        .submitLabel(.done)
                        .onSubmit { focus = nil }
                }
                Button(revealed ? "Hide password" : "Show password") {
                    revealed.toggle()
                }
            } header: {
                Text("Use sample text only")
            } footer: {
                Text("This example checks for two matching entries and then clears them.")
            }

            Section {
                Button("Submit") {
                    model.submit()
                    revealed = false
                    focus = nil
                }
                .disabled(!model.canSubmit)
                Button("Reset") {
                    model.reset()
                    revealed = false
                }
                .disabled(model.isEmpty)
            }
        }
        .navigationTitle("Password form")
        .navigationBarTitleDisplayMode(.inline)
        .onDisappear {
            model.reset()
            revealed = false
        }
    }
}
