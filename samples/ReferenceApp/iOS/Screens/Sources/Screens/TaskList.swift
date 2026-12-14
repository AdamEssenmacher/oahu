import OahuRuntime
import OahuSwiftUI
import SwiftUI

extension GalleryViewModel {
    var tasks: OahuKeyedList<TaskRow> { selection == .studio ? studioTasks : homeTasks }
    var favorites: [TaskRow] { tasks.filter(\.isFavorite) }
}

struct TaskList: View {
    let model: GalleryViewModel
    @State private var query = ""
    @State private var showingFilters = false
    @State private var favoritesOnly = false
    @State private var adding = false
    @State private var title = ""
    @State private var marked: Set<OahuKey> = []
    @State private var mode = EditMode.inactive

    var body: some View {
        let filtering = favoritesOnly || !query.isEmpty
        let matches = filtering ? model.tasks.filter {
            (!favoritesOnly || $0.isFavorite) && (query.isEmpty || $0.title.localizedCaseInsensitiveContains(query))
        } : nil
        List(selection: mode.isEditing ? $marked : nil) {
            if let matches {
                ForEach(matches) { row($0) }
            } else {
                ForEach(model.tasks) { row($0) }
                    .onMoveRow(in: { model.tasks }) { from, to in
                        model.moveTask(TaskMove(key: model.tasks[from].key, to: Int32(to)))
                    }
            }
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
                Button("Delete selected", systemImage: "trash", role: .destructive) {
                    model.deleteTasks(marked.map(\.string))
                    mode = .inactive
                }
                .disabled(marked.isEmpty)
            } else {
                Button("Filters", systemImage: "line.3.horizontal.decrease.circle") { showingFilters = true }
                Button("New task", systemImage: "plus") {
                    title = ""
                    adding = true
                }
            }
            EditButton()
        }
        .environment(\.editMode, $mode)
        .onChange(of: mode) { marked.removeAll() }
        .onChange(of: query) { marked.removeAll() }
        .sheet(isPresented: $showingFilters) {
            NavigationStack {
                Form { Toggle("Favorites only", isOn: $favoritesOnly) }
                    .navigationTitle("Filters")
                    .navigationBarTitleDisplayMode(.inline)
                    .toolbar { Button("Done") { showingFilters = false } }
            }
            .presentationDetents([.medium, .large])
        }
        .sheet(isPresented: $adding) {
            NavigationStack {
                Form { TextField("Task title", text: $title) }
                    .navigationTitle("New task")
                    .navigationBarTitleDisplayMode(.inline)
                    .toolbar {
                        ToolbarItem(placement: .cancellationAction) {
                            Button("Cancel") { adding = false }
                        }
                        ToolbarItem(placement: .confirmationAction) {
                            Button("Add") {
                                model.addTask(title)
                                adding = false
                            }
                            .disabled(title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                        }
                    }
            }
            .presentationDetents([.medium, .large])
        }
    }

    private func row(_ task: TaskRow) -> some View {
        NavigationLink(value: ProjectRoute.task(task.id, visit: 0)) {
            Label(task.title, systemImage: task.isFavorite ? "star.fill" : "doc.text")
        }
        .tag(task.id)
        .contextMenu {
            Button(task.isFavorite ? "Remove from Favorites" : "Add to Favorites") {
                model.toggleTaskFavorite(task.key)
            }
            if let url = URL(string: "oahu-reference://task/" + task.key) {
                ShareLink("Share task link", item: url)
            }
            delete(task)
        }
        .swipeActions { delete(task) }
    }

    private func delete(_ task: TaskRow) -> some View {
        Button("Delete", systemImage: "trash", role: .destructive) { model.deleteTasks([task.key]) }
    }
}

struct FavoritesGrid: View {
    let model: GalleryViewModel

    var body: some View {
        ScrollView {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 150))]) {
                ForEach(model.favorites) { task in
                    NavigationLink(destination: TaskDestination(model: model, key: task.id)) {
                        VStack(alignment: .leading, spacing: 12) {
                            Image(systemName: "star.fill").foregroundStyle(.yellow).accessibilityHidden(true)
                            Text(task.title).font(.headline)
                        }
                        .frame(maxWidth: .infinity, minHeight: 96, alignment: .topLeading)
                        .padding()
                        .background(.quaternary, in: .rect(cornerRadius: 16))
                    }
                    .buttonStyle(.plain)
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
        } else {
            ContentUnavailableView(linked ? "Task unavailable" : "Task deleted", systemImage: "trash")
                .navigationTitle("Task")
        }
    }
}
