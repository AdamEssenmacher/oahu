import OahuSwiftUI
import SwiftUI

// A task can be open in both tabs. Only one visit is editing it.
extension EnvironmentValues {
    @Entry var taskVisit: GalleryTab = .projects
}

struct TaskDetailViewModelScreen: View {
    let model: TaskDetailViewModel
    @Environment(\.taskVisit) private var visit
    @Environment(ProjectNavigation.self) private var navigation
    @Environment(\.dismiss) private var dismiss

    private var isEditingHere: Bool {
        navigation.inlineEditor?.visit == visit && navigation.inlineEditor?.model === model
    }

    var body: some View {
        if isEditingHere {
            let guarded = model.hasChanges || model.phase == .saving
            InlineTitleEditor(model: model)
                .navigationTitle("Rename task")
                .navigationBarBackButtonHidden(guarded)
                .onDisappear {
                    if isEditingHere && !model.hasChanges && model.phase == .editing {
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
                Button(model.completed ? "Reopen task" : "Mark complete") {
                    model.toggleCompleted()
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
        Form {
            OahuSettled($model.draftTitle, id: ObjectIdentifier(model)) { text in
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
    }
}
