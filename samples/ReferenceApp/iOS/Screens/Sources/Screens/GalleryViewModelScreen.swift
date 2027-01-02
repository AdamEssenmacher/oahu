import OahuSwiftUI
import SwiftUI

struct GalleryViewModelScreen: View {
    @State private var navigation = ProjectNavigation()
    @State private var confirmingRecovery = false
    @State private var selectedTab = GalleryTab.explore

    @Bindable var model: GalleryViewModel

    private var workspace: Binding<Workspace> {
        Binding(
            get: { model.selection },
            set: { [navigation] workspace in
                guard workspace != model.selection else { return }
                navigation.request { [weak navigation] in
                    navigation?.path = []
                    model.selection = workspace
                }
            }
        )
    }

    var body: some View {
        Group {
            switch model.storage {
            case .loading: ProgressView("Opening planner")
            case .readFailed, .invalidPlanner:
                ContentUnavailableView {
                    Label("Couldn’t open planner", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(model.storage == .invalidPlanner
                        ? "The saved file is damaged or uses an unsupported format."
                        : "Check that the planner file is accessible and try again.")
                } actions: {
                    VStack {
                        Button("Try again") { model.loadPlanner() }
                        if model.storage == .invalidPlanner {
                            Button("Use example tasks") { confirmingRecovery = true }
                        }
                    }
                }
                .alert("Start with example tasks?", isPresented: $confirmingRecovery) {
                    Button("Cancel", role: .cancel) {}
                    Button("Start over", role: .destructive) { model.recoverPlanner() }
                } message: {
                    Text("The app will keep a backup of the original file on this device and replace both workspaces with example tasks.")
                }
            default:
                tabs
                    .safeAreaInset(edge: .bottom) {
                        if model.storage == .conflict {
                            Text("Another window changed the planner. These edits aren’t saved. Reopen the app to load the latest tasks.")
                                .padding().background(.regularMaterial)
                        } else if model.storage == .writeFailed {
                            Button("Changes unsaved. Retry") { model.retryWrite() }
                                .buttonStyle(.bordered)
                        }
                    }
            }
        }
        .task { await model.loadPlanner() }
    }

    @ViewBuilder private var tabs: some View {
        @Bindable var state = navigation
        TabView(selection: $selectedTab) {
            NavigationStack {
                List {
                    Section("First steps") {
                        NavigationLink {
                            OahuMountView(id: model.counterId)
                        } label: {
                            ExploreLabel(title: "Counter", icon: "plus.forwardslash.minus")
                        }
                        NavigationLink {
                            OahuMountView(id: model.loadsId)
                        } label: {
                            ExploreLabel(title: "View cancellation", icon: "stop.circle")
                        }
                    }
                    Section("Input") {
                        NavigationLink {
                            OahuMountView(id: model.editingId)
                        } label: {
                            ExploreLabel(title: "Text editing", icon: "text.cursor")
                        }
                        NavigationLink {
                            OahuMountView(id: model.passwordFormId)
                        } label: {
                            ExploreLabel(title: "Password form", icon: "lock")
                        }
                        NavigationLink {
                            OahuMountView(id: model.controlsId)
                        } label: {
                            ExploreLabel(title: "Dependent controls", icon: "slider.horizontal.3")
                        }
                    }
                    Section("Navigation") {
                        NavigationLink {
                            WorkspaceDrawer(selection: workspace)
                        } label: {
                            ExploreLabel(title: "Workspace drawer", icon: "sidebar.left")
                        }
                    }
                    Section("Existing view models") {
                        NavigationLink {
                            DigestDemo(gallery: model)
                        } label: {
                            ExploreLabel(title: "Digest settings", icon: "envelope")
                        }
                    }
                }
                .navigationTitle("Explore")
            }
            .tabItem { Label("Explore", systemImage: "safari") }
            .tag(GalleryTab.explore)

            WorkspaceBrowser(selection: workspace) {
                List {
                    NavigationLink(value: ProjectRoute.tasks) {
                        Label(model.project, systemImage: "folder")
                    }
                    NavigationLink(value: ProjectRoute.agenda) {
                        Label("Agenda", systemImage: "calendar")
                    }
                    NavigationLink(value: ProjectRoute.inbox(model.inboxId)) {
                        Label("Task inbox", systemImage: "tray")
                    }
                }
                .navigationDestination(for: ProjectRoute.self) { route in
                    switch route {
                    case .agenda: AgendaView(model: model)
                    case .tasks: TaskList(model: model).id(model.selection)
                    case .inbox(let id): OahuMountView(id: id)
                    case .task(let key, let visit):
                        TaskDestination(model: model, key: key, linked: visit != 0)
                    }
                }
                .navigationTitle("Projects")
            }
            .tabItem { Label("Projects", systemImage: "folder") }
            .tag(GalleryTab.projects)

            NavigationStack(path: Binding(get: { navigation.favoritesPath },
                                          set: { navigation.systemSetFavoritesPath($0) })) {
                // Replacing the whole stack while a task is open in it crashes iOS 17 and 18.
                FavoritesGrid(model: model)
                    .id(model.selection)
            }
            .tabItem { Label("Favorites", systemImage: "star") }
            .tag(GalleryTab.favorites)
            .environment(\.taskVisit, .favorites)
        }
        .environment(navigation)
        // TabView can select the destination before the editor approves it.
        // Reflect the accepted tab while a confirmation or save is pending.
        .onChange(of: selectedTab) { [navigation] _, proposed in
            guard navigation.tab != proposed else { return }
            navigation.request { [weak navigation] in navigation?.tab = proposed }
            selectedTab = navigation.tab
        }
        .onChange(of: navigation.tab) { _, accepted in selectedTab = accepted }
        // Favorites belong to a workspace, so a new workspace starts at the grid.
        .onChange(of: model.selection) { navigation.favoritesPath = [] }
        .alert("Discard changes?", isPresented: $state.confirming) {
            Button("Keep editing", role: .cancel) { navigation.keepEditing() }
            Button("Discard", role: .destructive) { navigation.discardAndContinue() }
        }
        .onChange(of: model.pendingLink, initial: true) {
            if let link = model.pendingLink { navigation.open(link, in: model) }
        }
    }
}

// Keep the symbol separate from the wrapping title at large text sizes.
private struct ExploreLabel: View {
    let title: String
    let icon: String
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        if typeSize.isAccessibilitySize {
            HStack {
                Image(systemName: icon).accessibilityHidden(true)
                Text(title)
            }
        } else {
            Label(title, systemImage: icon)
        }
    }
}

// Segments have a fixed label height. A menu gives the selected value the whole row.
struct AdaptivePicker<Value: Hashable>: View {
    let title: String
    @Binding var selection: Value
    let choices: [(label: String, value: Value)]
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        let picker = Picker(title, selection: $selection) {
            ForEach(choices, id: \.value) { choice in
                Text(choice.label).tag(choice.value)
            }
        }
        if typeSize.isAccessibilitySize {
            picker.pickerStyle(.menu).labelsHidden()
        } else {
            picker.pickerStyle(.segmented)
        }
    }
}
