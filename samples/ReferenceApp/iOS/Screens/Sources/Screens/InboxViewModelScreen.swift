import SwiftUI

struct InboxViewModelScreen: View {
    let model: InboxViewModel
    @State private var completions = 0

    var body: some View {
        List {
            Section("Suggestion") {
                Text("Completed refreshes: \(completions)")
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
                    Button("Hold next reply") { model.refresh(.held) }
                }
            } header: {
                Text("Example controls")
            } footer: {
                Text("Hold a reply, refresh again, then release the older reply. The newer task should stay.")
            }
        }
        .navigationTitle("Task inbox")
        .navigationBarTitleDisplayMode(.inline)
        .refreshable { await pullToRefresh() }
        // Back removes this placement. The workspace still owns the mounted screen.
        .onDisappear { model.cancel() }
        .task {
            for await outcome in model.finished {
                if outcome == .succeeded { completions += 1 }
            }
        }
    }

    // A generated method starts the request. Its return does not mean the service finished.
    @MainActor
    private func pullToRefresh() async {
        var outcomes = model.finished.makeAsyncIterator()
        model.refresh(.normal)
        _ = await outcomes.next()
    }
}
