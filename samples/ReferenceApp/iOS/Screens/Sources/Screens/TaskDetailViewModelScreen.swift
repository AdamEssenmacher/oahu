import OahuSwiftUI
import SwiftUI

struct TaskDetailViewModelScreen: View {
    let model: TaskDetailViewModel
    @State private var visit = UUID()
    @Environment(ProjectNavigation.self) private var navigation
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        if navigation.inlineEditor?.visit == visit {
            let guarded = model.hasChanges || model.phase == .saving
            InlineTitleEditor(model: model)
                .navigationTitle("Rename task")
                .navigationBarBackButtonHidden(guarded)
                .onDisappear {
                    if navigation.inlineEditor?.visit == visit && !model.hasChanges && model.phase == .editing {
                        navigation.discardAndContinue()
                    }
                }
                .toolbar {
                    if guarded {
                        ToolbarItem(placement: .topBarLeading) {
                            Button("Back", systemImage: "chevron.backward") {
                                navigation.request { dismiss() }
                            }
                        }
                    }
                }
        } else {
            List {
                Section("Task details") {
                    Text(model.title).font(.title2.bold())
                    Button {
                        model.toggleFavorite()
                    } label: {
                        Label(model.isFavorite ? "Remove from Favorites" : "Add to Favorites",
                              systemImage: model.isFavorite ? "star.slash" : "star")
                    }
                }
                TaskEditorButton(model: model)
                Button("Rename in place") {
                    model.beginEdit()
                    navigation.inlineEditor = (visit, model)
                }
                NavigationLink("Schedule") {
                    TaskSchedule(model: model)
                }
            }
            .navigationTitle("Task")
        }
    }
}

private struct InlineTitleEditor: View {
    @Bindable var model: TaskDetailViewModel
    @Environment(ProjectNavigation.self) private var navigation

    var body: some View {
        @Bindable var navigation = navigation
        Form {
            OahuSettled($model.draftTitle) { text in
                TextField("Title", text: text)
                    .autocorrectionDisabled()
                    .textInputAutocapitalization(.never)
            }
            Button("Save title") {
                Task {
                    await model.save(false)
                    if model.phase == .saved { navigation.finishInlineEdit() }
                }
            }
            .disabled(!model.canSave)
            Button("Cancel", role: .cancel) {
                navigation.request {}
            }
        }
        .disabled(model.phase == .saving)
        .alert("Discard changes?", isPresented: $navigation.confirming) {
            Button("Keep editing", role: .cancel) { navigation.keepEditing() }
            Button("Discard", role: .destructive) { navigation.discardAndContinue() }
        }
    }
}
