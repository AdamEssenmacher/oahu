import OahuSwiftUI
import SwiftUI

struct EditingViewModelScreen: View {
    @Bindable var model: EditingViewModel
    @State private var delivery = SearchDelivery()

    var body: some View {
        Form {
            Section("Edit policy") {
                AdaptivePicker(title: "Policy", selection: $model.policy, choices: [
                    ("Accept", .accept), ("Uppercase", .uppercase),
                    ("Refuse", .refuse), ("Letters", .letters),
                ])
            }
            Section("Title") {
                OahuSettled($model.title, id: ObjectIdentifier(model)) { text in
                    TextField("Title", text: text)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                        .onSubmit { model.save() }
                }
                Text("Managed: \(model.title)").accessibilityIdentifier("editing.managed")
                Text("Saved: \(model.savedTitle)").accessibilityIdentifier("editing.saved")
                Button("Save") { model.save() }
                Button("Replace from C#") { model.replaceTitle() }
            }
            Section("More") {
                OahuSettled($model.notes, id: ObjectIdentifier(model)) { text in
                    TextField("Notes", text: text, axis: .vertical)
                        .lineLimit(2...5)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                }
                NavigationLink("Search") {
                    OahuSettled(delivery.observing($model.query), id: ObjectIdentifier(model)) { query in
                        List {
                            Text("Query: \(model.query)")
                                .accessibilityIdentifier("editing.query")
                                .reporting(delivery)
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
        .navigationBarTitleDisplayMode(.inline)
    }
}
