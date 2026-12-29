import OahuRuntime
import OahuSwiftUI
import SwiftUI

extension GalleryViewModel {
    var tasks: OahuKeyedList<TaskRow> { selection == .studio ? studioTasks : homeTasks }
    var favorites: [TaskRow] { tasks.filter(\.isFavorite) }
}

struct TaskList: View {
    let model: GalleryViewModel
    enum Sheet: Int, Identifiable {
        case filters, newTask
        var id: Int { rawValue }
    }

    @State private var query = ""
    @Environment(ProjectNavigation.self) private var navigation
    @State private var favoritesOnly = false
    @State private var marked: Set<OahuKey> = []
    @State private var mode = EditMode.inactive
    @State private var plain = PlainTasks()
    private static let allowsSelection = ProcessInfo.processInfo.environment["OAHU_NO_SELECTION"] != "1"

    var body: some View {
        let _ = moveLog("body \(PlainTasks.on ? plain.order : model.tasks.map(\.title).joined(separator: ", "))")
        @Bindable var navigation = navigation
        let filtering = favoritesOnly || !query.isEmpty
        let matches = filtering ? model.tasks.filter {
            (!favoritesOnly || $0.isFavorite) && (query.isEmpty || $0.title.localizedCaseInsensitiveContains(query))
        } : nil
        List(selection: mode.isEditing && Self.allowsSelection ? $marked : nil) {
            if PlainTasks.on {
                // The same list with an array of its own and SwiftUI's onMove alone.
                ForEach(plain.tasks) { plainRow($0) }
                    .onMove { offsets, to in
                        moveLog("drop \(Array(offsets)) to \(to)")
                        plain.tasks.move(fromOffsets: offsets, toOffset: to)
                        moveLog("model \(plain.order)")
                    }
            } else if let matches {
                ForEach(matches) { row($0) }
            } else {
                ForEach(model.tasks) { row($0) }
                    .loggedMoveRow(in: { model.tasks }) { from, to in
                        model.moveTask(TaskMove(key: model.tasks[from].key, to: Int32(to)))
                    }
            }
        }
        .onAppear {
            moveLog("plain \(PlainTasks.on) selection \(Self.allowsSelection)")
            if PlainTasks.on, plain.tasks.isEmpty { plain.load(model.tasks) }
        }
        .overlay {
            if matches?.isEmpty ?? model.tasks.isEmpty {
                ContentUnavailableView("No matching tasks", systemImage: "checklist")
            }
        }
        .navigationTitle(model.project)
        .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: "Search tasks")
        .toolbar {
            if mode.isEditing {
                let selected = marked.intersection(matches?.map(\.id) ?? model.tasks.map(\.id))
                Button("Delete selected", systemImage: "trash", role: .destructive) {
                    model.deleteTasks(selected.map(\.string))
                    mode = .inactive
                }
                .disabled(selected.isEmpty)
            } else {
                Button("Filters", systemImage: "line.3.horizontal.decrease.circle") { navigation.listSheet = .filters }
                Button("New task", systemImage: "plus") {
                    navigation.listSheet = .newTask
                }
            }
            EditButton()
        }
        .environment(\.editMode, $mode)
        .onChange(of: mode) { marked.removeAll() }
        .onChange(of: query) { marked.removeAll() }
        .safeAreaInset(edge: .bottom) {
            if !mode.isEditing { UndoDeletion(model: model) }
        }
        .sheet(item: $navigation.listSheet) { destination in
            switch destination {
            case .filters:
                TaskFilters(favoritesOnly: favoritesOnly) { favoritesOnly = $0 }
            case .newTask:
                NewTask(model: model, workspace: model.selection)
            }
        }
    }

    private func plainRow(_ task: PlainTasks.Row) -> some View {
        NavigationLink(value: ProjectRoute.task(task.id, visit: 0)) {
            Label(task.title, systemImage: task.isFavorite ? "star.fill" : "doc.text")
                .strikethrough(false)
                .accessibilityValue("")
        }
        .tag(task.id)
        .contextMenu { Button("Nothing") {} }
        .swipeActions { Button("Delete", systemImage: "trash", role: .destructive) {} }
    }

    private func row(_ task: TaskRow) -> some View {
        NavigationLink(value: ProjectRoute.task(task.id, visit: 0)) {
            Label(task.title, systemImage: task.isFavorite ? "star.fill" : "doc.text")
                .strikethrough(task.completed)
                .accessibilityValue(task.completed ? "Completed" : "")
        }
        .tag(task.id)
        .contextMenu { TaskActions(model: model, task: task) }
        .swipeActions {
            Button("Delete", systemImage: "trash", role: .destructive) {
                model.deleteTasks([task.key])
            }
        }
    }
}

private struct UndoDeletion: View {
    let model: GalleryViewModel

    var body: some View {
        if model.canUndoDelete {
            Button("Undo Delete", systemImage: "arrow.uturn.backward") { model.undoDelete() }
                .buttonStyle(.bordered)
                .padding(.vertical, 6)
                .frame(maxWidth: .infinity)
                .background(.bar)
        }
    }
}

private struct TaskFilters: View {
    @State var favoritesOnly: Bool
    let apply: (Bool) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form { Toggle("Favorites only", isOn: $favoritesOnly) }
                .navigationTitle("Filters")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) {
                        Button("Cancel") { dismiss() }
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("Done") {
                            apply(favoritesOnly)
                            dismiss()
                        }
                    }
                }
        }
        .presentationDetents([.medium, .large])
    }
}

private struct NewTask: View {
    let model: GalleryViewModel
    let workspace: Workspace
    @Environment(ProjectNavigation.self) private var navigation
    @Environment(\.dismiss) private var dismiss
    @State private var confirming = false

    var body: some View {
        let title = Binding(get: { navigation.newTitles[workspace] ?? "" },
                            set: { navigation.newTitles[workspace] = $0 })
        let blank = title.wrappedValue.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        NavigationStack {
            Form {
                Section {
                    TextField("Task title", text: title)
                } footer: {
                    Text("Swipe down to keep a draft in this workspace until you quit the app.")
                }
            }
            .navigationTitle("New task")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") {
                        if blank { dismiss() } else { confirming = true }
                    }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Add") {
                        model.addTask(title.wrappedValue)
                        navigation.newTitles[workspace] = nil
                        dismiss()
                    }
                    .disabled(blank || model.selection != workspace)
                }
            }
            .alert("Discard new task?", isPresented: $confirming) {
                Button("Keep editing", role: .cancel) {}
                Button("Discard", role: .destructive) {
                    navigation.newTitles[workspace] = nil
                    dismiss()
                }
            }
        }
        .presentationDragIndicator(.visible)
    }
}

private struct TaskShare: View {
    let task: TaskRow

    var body: some View {
        if let url = URL(string: "oahu-reference://task/" + task.key) {
            ShareLink(item: url) {
                Label("Share task link", systemImage: "square.and.arrow.up")
            }
            .accessibilityHint("This link opens the task in this local example.")
        }
    }
}

private struct TaskActions: View {
    let model: GalleryViewModel
    let task: TaskRow

    var body: some View {
        Button(task.isFavorite ? "Remove from Favorites" : "Add to Favorites",
               systemImage: task.isFavorite ? "star.slash" : "star") {
            model.toggleTaskFavorite(task.key)
        }
        TaskShare(task: task)
        Button("Delete", systemImage: "trash", role: .destructive) { model.deleteTasks([task.key]) }
    }
}

struct FavoritesGrid: View {
    let model: GalleryViewModel

    var body: some View {
        ScrollView {
            let favorites = model.favorites
            if !favorites.isEmpty {
                Text(favorites.count == 1 ? "1 favorite" : "\(favorites.count) favorites")
                    .foregroundStyle(.secondary)
                    .accessibilityIdentifier("favorites.count")
            }
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 150))]) {
                ForEach(favorites) { task in
                    NavigationLink(destination: TaskDestination(model: model, key: task.id)) {
                        VStack(alignment: .leading, spacing: 12) {
                            Image(systemName: "star.fill").foregroundStyle(.yellow).accessibilityHidden(true)
                            Text(task.title).font(.headline).strikethrough(task.completed)
                                .accessibilityValue(task.completed ? "Completed" : "")
                        }
                        .frame(maxWidth: .infinity, minHeight: 96, alignment: .topLeading)
                        .padding()
                        .background(.quaternary, in: .rect(cornerRadius: 16))
                    }
                    .buttonStyle(.plain)
                    .contextMenu { TaskActions(model: model, task: task) }
                }
            }
            .padding()
        }
        .overlay {
            if model.favorites.isEmpty {
                ContentUnavailableView("No favorites", systemImage: "star",
                    description: Text("Open a project task and add it to Favorites."))
            }
        }
        .safeAreaInset(edge: .bottom) { UndoDeletion(model: model) }
        .navigationTitle("Favorites")
    }
}

struct TaskDestination: View {
    let model: GalleryViewModel
    let key: OahuKey
    var linked = false

    var body: some View {
        // Resolve against the full board even when the task stops matching a filter.
        if let task = model.tasks[key: key] {
            OahuMountView(id: task.mountId)
                .id(task.mountId)
                .toolbar { TaskShare(task: task) }
        } else {
            ContentUnavailableView(linked ? "Task unavailable" : "Task deleted", systemImage: "trash")
                .navigationTitle("Task")
        }
    }
}
