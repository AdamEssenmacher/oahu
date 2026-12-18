import OahuSwiftUI
import SwiftUI

struct GalleryViewModelScreen: View {
    @State private var navigation = ProjectNavigation()
    @State private var selectedTab = GalleryTab.explore

    @Bindable var model: GalleryViewModel

    private var workspace: Binding<Workspace> {
        Binding(
            get: { model.selection },
            set: { workspace in
                guard workspace != model.selection else { return }
                navigation.request { [weak navigation] in
                    navigation?.path = []
                    model.selection = workspace
                }
            }
        )
    }

    var body: some View {
        @Bindable var state = navigation
        TabView(selection: $selectedTab) {
            NavigationStack {
                List {
                    Section("First steps") {
                        NavigationLink {
                            OahuMountView(id: model.counterId)
                        } label: {
                            Label("Counter", systemImage: "plus.forwardslash.minus")
                        }
                        NavigationLink {
                            OahuMountView(id: model.loadsId)
                        } label: {
                            Label("View cancellation", systemImage: "stop.circle")
                        }
                    }
                    Section("Input") {
                        NavigationLink {
                            OahuMountView(id: model.editingId)
                        } label: {
                            Label("Text editing", systemImage: "text.cursor")
                        }
                        NavigationLink {
                            OahuMountView(id: model.passwordFormId)
                        } label: {
                            Label("Password form", systemImage: "lock")
                        }
                        NavigationLink {
                            OahuMountView(id: model.controlsId)
                        } label: {
                            Label("Dependent controls", systemImage: "slider.horizontal.3")
                        }
                    }
                    Section("Navigation") {
                        NavigationLink {
                            WorkspaceDrawer(selection: workspace)
                        } label: {
                            Label("Workspace drawer", systemImage: "sidebar.left")
                        }
                    }
                    Section("Existing view models") {
                        NavigationLink {
                            DigestDemo(gallery: model)
                        } label: {
                            Label("Digest settings", systemImage: "envelope")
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
                    NavigationLink(value: ProjectRoute.inbox(model.inboxId)) {
                        Label("Task inbox", systemImage: "tray")
                    }
                }
                .navigationDestination(for: ProjectRoute.self) { route in
                    switch route {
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

            NavigationStack {
                FavoritesGrid(model: model)
            }
            .id(model.selection)
            .tabItem { Label("Favorites", systemImage: "star") }
            .tag(GalleryTab.favorites)
            .environment(\.taskVisit, .favorites)
        }
        .environment(navigation)
        // TabView can select the destination before the editor approves it.
        // Reflect the accepted tab while a confirmation or save is pending.
        .onChange(of: selectedTab) { _, proposed in
            guard navigation.tab != proposed else { return }
            navigation.request { [weak navigation] in navigation?.tab = proposed }
            selectedTab = navigation.tab
        }
        .onChange(of: navigation.tab) { _, accepted in selectedTab = accepted }
        .alert("Discard changes?", isPresented: $state.confirming) {
            Button("Keep editing", role: .cancel) { navigation.keepEditing() }
            Button("Discard", role: .destructive) { navigation.discardAndContinue() }
        }
        .onChange(of: model.pendingLink, initial: true) {
            if let link = model.pendingLink { navigation.open(link, in: model) }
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
