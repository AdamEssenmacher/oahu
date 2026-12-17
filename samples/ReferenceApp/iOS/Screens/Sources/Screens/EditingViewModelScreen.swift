import OahuSwiftUI
import SwiftUI

struct EditingViewModelScreen: View {
    @Environment(\.dynamicTypeSize) private var typeSize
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
                OahuSettled($model.title) { text in
                    TextField("Title", text: text)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                        .onSubmit { model.save() }
                }
                Text("Managed: \(model.title)").accessibilityIdentifier("editing.managed")
                Text("Saved: \(model.savedTitle)").accessibilityIdentifier("editing.saved")
                if !typeSize.isAccessibilitySize {
                    HStack {
                        Button("Save") { model.save() }
                        Spacer()
                        Button("Replace from C#") { model.replaceTitle() }
                    }
                    .buttonStyle(.borderless)
                }
            }
            if typeSize.isAccessibilitySize {
                Section("Actions") {
                    Button("Save title") { model.save() }
                    Button("Replace") { model.replaceTitle() }
                        .accessibilityHint("Replaces the title from C#.")
                }
            }
            Section("More") {
                OahuSettled($model.notes) { text in
                    TextField("Notes", text: text, axis: .vertical)
                        .lineLimit(2...5)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                }
                NavigationLink("Search") {
                    OahuSettled(delivery.observing($model.query)) { query in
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
