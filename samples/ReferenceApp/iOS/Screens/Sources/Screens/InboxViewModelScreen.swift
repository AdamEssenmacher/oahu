import SwiftUI

// A size class change replaces the stack, but the same inbox visit continues.
@MainActor @Observable
final class InboxVisit {
    var completions = 0
    var heldCallsReturned = 0
    @ObservationIgnored private(set) weak var model: InboxViewModel?
    @ObservationIgnored private var listener: Task<Void, Never>?

    func connect(_ model: InboxViewModel) {
        guard self.model !== model else { return }
        self.model = model
        listener?.cancel()
        listener = Task { [weak self, events = model.finished] in
            for await outcome in events {
                if outcome == .succeeded { self?.completions += 1 }
            }
        }
    }

    func end() {
        model?.cancel()
        model = nil
        listener?.cancel()
        listener = nil
    }

    deinit { listener?.cancel() }
}

struct InboxViewModelScreen: View {
    let model: InboxViewModel
    @Environment(ProjectNavigation.self) private var navigation

    var body: some View {
        let visit = navigation.inbox
        List {
            Section("Suggestion") {
                Text("Completed refreshes: \(visit.completions)")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .accessibilityIdentifier("inbox.completions")
                if let title = model.suggestion {
                    Text(title)
                    Button("Add to project") { model.accept() }
                        .disabled(model.busy)
                } else {
                    Text("Pull down to fetch a task.").foregroundStyle(.secondary)
                }
                if let problem = model.problem {
                    Text(problem).foregroundStyle(.red)
                    Button("Retry") { model.refresh(.normal) }
                } else {
                    Button("Refresh inbox") { model.refresh(.normal) }
                }
                if model.busy {
                    HStack {
                        ProgressView()
                        Text("Refreshing inbox")
                        Spacer()
                        Button("Cancel") { model.cancel() }
                    }
                }
            }

            Section {
                Button("Simulate offline") { model.refresh(.offline) }
                if model.holding {
                    Button("Release reply") { model.releaseReply() }
                } else {
                    Button("Hold next reply") {
                        Task {
                            await model.refresh(.held)
                            visit.heldCallsReturned += 1
                        }
                    }
                }
            } header: {
                Text("Example controls")
            } footer: {
                VStack(alignment: .leading) {
                    Text("Held calls returned: \(visit.heldCallsReturned)")
                        .accessibilityIdentifier("inbox.heldReturns")
                    Text("Hold a reply, refresh again, then release the older reply. The newer task should stay.")
                }
            }
        }
        .navigationTitle("Task inbox")
        .navigationBarTitleDisplayMode(.inline)
        .refreshable { await model.refresh(.normal) }
        .onAppear { visit.connect(model) }
    }
}
