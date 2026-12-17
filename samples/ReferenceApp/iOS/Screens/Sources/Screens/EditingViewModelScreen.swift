import OahuSwiftUI
import SwiftUI

struct EditingViewModelScreen: View {
    @Bindable var model: EditingViewModel

    var body: some View {
        Form {
            Section("Edit policy") {
                Picker("Policy", selection: $model.policy) {
                    Text("Accept").tag(EditPolicy.accept)
                    Text("Uppercase").tag(EditPolicy.uppercase)
                    Text("Refuse").tag(EditPolicy.refuse)
                    Text("Letters").tag(EditPolicy.letters)
                }
                .pickerStyle(.segmented)
            }
            Section("Title") {
                OahuSettled($model.title) { text in
                    TextField("Title", text: text)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                        .onSubmit { model.save() }
                }
                HStack {
                    Button("Save") { model.save() }
                    Spacer()
                    Button("Replace from C#") { model.replaceTitle() }
                }
                .buttonStyle(.borderless)
                Text("Managed: \(model.title)").accessibilityIdentifier("editing.managed")
                Text("Saved: \(model.savedTitle)").accessibilityIdentifier("editing.saved")
            }
            Section("More controls") {
                OahuSettled($model.notes) { text in
                    TextField("Notes", text: text, axis: .vertical)
                        .lineLimit(2...5)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                }
                NavigationLink("Search") {
                    OahuSettled($model.query) { query in
                        List {
                            Text("Query: \(model.query)").accessibilityIdentifier("editing.query")
                            ForEach(["Atlas", "Field guide", "Pocket map"], id: \.self) { title in
                                if model.query.isEmpty || title.localizedCaseInsensitiveContains(model.query) {
                                    Text(title)
                                }
                            }
                        }
                        .searchable(text: query, placement: .navigationBarDrawer(displayMode: .always))
                    }
                    .navigationTitle("Search")
                }
            }
        }
        .navigationTitle("Text editing")
    }
}
