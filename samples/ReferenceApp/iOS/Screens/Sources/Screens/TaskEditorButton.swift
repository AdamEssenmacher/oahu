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
        guard editing, presenter.presentedViewController == nil else { return }
        let coordinator = context.coordinator
        let sheet = UIHostingController(rootView: TaskEditor(model: model, coordinator: coordinator))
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
        var afterClose: (() -> Void)?
        @ObservationIgnored weak var sheet: UIViewController?

        init(model: TaskDetailViewModel, editing: Binding<Bool>) {
            self.model = model
            self.editing = editing
        }

        func presentationControllerShouldDismiss(_ presentationController: UIPresentationController) -> Bool {
            model.phase != .saving && !model.hasChanges
        }

        func presentationControllerDidDismiss(_ presentationController: UIPresentationController) {
            model.discard()
            editing.wrappedValue = false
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
            editing.wrappedValue = false
            let action = afterClose
            afterClose = nil
            sheet?.dismiss(animated: true, completion: action)
        }
    }
}

private struct TaskEditor: View {
    @Bindable var model: TaskDetailViewModel
    @Bindable var coordinator: EditorPresenter.Coordinator
    @State private var failNext = false

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Button("Cancel") { coordinator.requestClose() }
                    .disabled(model.phase == .saving)
                Spacer()
                Text("Edit task").font(.headline).accessibilityAddTraits(.isHeader)
                    .accessibilityIdentifier("editor.heading")
                Spacer()
                if model.phase == .saving {
                    ProgressView("Saving")
                } else {
                    Button(model.phase == .failed ? "Retry" : "Save") {
                        model.save(failNext)
                        failNext = false
                    }
                    .disabled(!model.canSave)
                    .bold()
                }
            }
            .buttonStyle(.bordered)
            .padding()
            .padding(.top, 16)
            if model.phase == .failed {
                Text("Save failed. Your draft is here.")
                    .foregroundStyle(.red)
                Text("Saved: \(model.title) · \(model.duration.components.seconds / 60) min")
                    .font(.footnote)
                    .accessibilityIdentifier("editor.saved")
            }
            Form {
                OahuSettled($model.draftTitle) { text in
                    TextField("Title", text: text)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                }
                Stepper("Minutes: \(model.draftMinutes)", value: $model.draftMinutes, in: 15...480, step: 15)
                Toggle("Fail next save", isOn: $failNext)
            }
            .disabled(model.phase == .saving)
        }
        .onChange(of: model.phase) {
            if model.phase == .saved {
                coordinator.dismiss()
            } else if model.phase == .failed, coordinator.afterClose != nil {
                coordinator.confirming = true
            }
        }
        .alert("Discard changes?", isPresented: $coordinator.confirming) {
            Button("Keep editing", role: .cancel) { coordinator.afterClose = nil }
            Button("Discard", role: .destructive) { coordinator.close() }
        }
    }
}
