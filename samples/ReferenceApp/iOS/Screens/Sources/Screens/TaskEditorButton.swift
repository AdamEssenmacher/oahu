import OahuSwiftUI
import SwiftUI
import UIKit

// Each placement presents its own sheet. Only the mounted task owns the draft.
struct TaskEditorButton: View {
    let model: TaskDetailViewModel
    @State private var editing = false

    var body: some View {
        Button("Edit task") {
            model.beginEdit()
            editing = true
        }
        .background(EditorPresenter(model: model, editing: $editing))
    }
}

// Own the presentation controller so a rejected interactive dismissal can ask for confirmation.
struct EditorPresenter: UIViewControllerRepresentable {
    let model: TaskDetailViewModel
    @Binding var editing: Bool
    @Environment(ProjectNavigation.self) private var navigation

    func makeUIViewController(context: Context) -> UIViewController { UIViewController() }

    func makeCoordinator() -> Coordinator { Coordinator(model: model, editing: $editing) }

    func updateUIViewController(_ presenter: UIViewController, context: Context) {
        // On iOS 17 a final update can still carry the old binding after interactive dismissal.
        // Only a live edit session can start a presentation.
        guard editing, model.phase == .editing, context.coordinator.sheet == nil,
              presenter.presentedViewController == nil else { return }
        let coordinator = context.coordinator
        let editor = UIHostingController(rootView: TaskEditor(model: model, coordinator: coordinator))
        // Isolate the sheet's navigation bar from the presenting SwiftUI stack's bound path.
        let sheet = UINavigationController(rootViewController: editor)
        coordinator.configure(editor.navigationItem)
        sheet.modalPresentationStyle = .pageSheet
        sheet.sheetPresentationController?.detents = [.medium(), .large()]
        sheet.sheetPresentationController?.prefersGrabberVisible = true
        sheet.presentationController?.delegate = coordinator
        navigation.sheet = coordinator
        coordinator.sheet = sheet
        presenter.present(sheet, animated: true)
    }

    @MainActor @Observable
    final class Coordinator: NSObject, UIAdaptivePresentationControllerDelegate {
        let model: TaskDetailViewModel
        let editing: Binding<Bool>
        var confirming = false
        var failNext = false
        var afterClose: (() -> Void)?
        @ObservationIgnored weak var sheet: UIViewController?
        @ObservationIgnored weak var bar: UINavigationItem?

        func configure(_ item: UINavigationItem) {
            bar = item
            item.title = "Edit task"
            item.leftBarButtonItem = UIBarButtonItem(systemItem: .cancel, primaryAction: UIAction { [weak self] _ in
                self?.requestClose()
            })
            updateActions()
        }

        func updateActions() {
            guard let bar else { return }
            bar.leftBarButtonItem?.isEnabled = model.phase != .saving
            if model.phase == .saving {
                let progress = UIActivityIndicatorView(style: .medium)
                progress.accessibilityLabel = "Saving"
                progress.startAnimating()
                bar.rightBarButtonItem = UIBarButtonItem(customView: progress)
            } else {
                let action = UIAction(title: model.phase == .failed ? "Retry" : "Save") { [weak self] _ in
                    Task { await self?.save() }
                }
                let save = UIBarButtonItem(primaryAction: action)
                save.style = .done
                save.isEnabled = model.canSave
                bar.rightBarButtonItem = save
            }
        }

        private func save() async {
            guard editing.wrappedValue, model.canSave else { return }
            let simulateFailure = failNext
            failNext = false
            await model.save(simulateFailure)

            // Completion alone does not mean the write succeeded.
            if model.phase == .saved {
                dismiss()
            } else if model.phase == .failed {
                if afterClose != nil {
                    confirming = true
                } else {
                    UIAccessibility.post(notification: .announcement, argument: "Save failed. Your draft is here. Retry available.")
                }
            }
        }

        init(model: TaskDetailViewModel, editing: Binding<Bool>) {
            self.model = model
            self.editing = editing
        }

        func presentationControllerShouldDismiss(_ presentationController: UIPresentationController) -> Bool {
            model.phase != .saving && !model.hasChanges
        }

        func presentationControllerDidDismiss(_ presentationController: UIPresentationController) {
            editing.wrappedValue = false
            model.discard()
            failNext = false
            sheet = nil
        }

        func presentationControllerDidAttemptToDismiss(_ presentationController: UIPresentationController) {
            requestClose()
        }

        func requestClose(then action: (() -> Void)? = nil) {
            if model.phase == .saving {
                if let action { afterClose = action }
                return
            }
            afterClose = action
            guard model.hasChanges else {
                close()
                return
            }
            confirming = true
        }

        func close() {
            model.discard()
            dismiss()
        }

        func dismiss() {
            failNext = false
            editing.wrappedValue = false
            let action = afterClose
            afterClose = nil
            sheet?.dismiss(animated: true, completion: action)
            sheet = nil
        }
    }
}

private struct TaskEditor: View {
    @Bindable var model: TaskDetailViewModel
    @Bindable var coordinator: EditorPresenter.Coordinator

    var body: some View {
        Form {
            if model.phase == .failed {
                Section {
                    Label("Save failed. Your draft is here.", systemImage: "exclamationmark.triangle")
                        .foregroundStyle(.red)
                    Text("Saved: \(model.title) · \(model.duration.components.seconds / 60) min")
                        .font(.footnote)
                        .accessibilityIdentifier("editor.saved")
                }
            }
            Section {
                OahuSettled($model.draftTitle, id: ObjectIdentifier(model)) { text in
                    TextField("Title", text: text)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                }
                Stepper("Minutes: \(model.draftMinutes)", value: $model.draftMinutes, in: 15...480, step: 15)
            }
            Section("Example controls") {
                Toggle("Fail next save", isOn: $coordinator.failNext)
            }
        }
        .disabled(model.phase == .saving)
        .onChange(of: model.canSave) { coordinator.updateActions() }
        .onChange(of: model.phase) { coordinator.updateActions() }
        .alert("Discard changes?", isPresented: $coordinator.confirming) {
            Button("Keep editing", role: .cancel) { coordinator.afterClose = nil }
            Button("Discard", role: .destructive) { coordinator.close() }
        }
    }
}
