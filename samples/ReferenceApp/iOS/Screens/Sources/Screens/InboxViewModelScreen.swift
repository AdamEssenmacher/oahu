import SwiftUI

struct InboxViewModelScreen: View {
    let model: InboxViewModel
    @State private var completions = 0
    @State private var heldCallsReturned = 0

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
                    Button("Hold next reply") {
                        Task {
                            await model.refresh(.held)
                            heldCallsReturned += 1
                        }
                    }
                }
            } header: {
                Text("Example controls")
            } footer: {
                VStack(alignment: .leading) {
                    Text("Held calls returned: \(heldCallsReturned)")
                        .accessibilityIdentifier("inbox.heldReturns")
                    Text("Hold a reply, refresh again, then release the older reply. The newer task should stay.")
                }
            }
        }
        .navigationTitle("Task inbox")
        .navigationBarTitleDisplayMode(.inline)
        .refreshable { await model.refresh(.normal) }
        // Back removes this placement. The workspace still owns the mounted screen.
        .onDisappear { model.cancel() }
        .task {
            for await outcome in model.finished {
                if outcome == .succeeded { completions += 1 }
            }
        }
    }
}
