import OahuSwiftUI
import SwiftUI

struct GalleryViewModelScreen: View {
    private enum ProjectRoute: Hashable { case tasks, inbox(Int64) }

    @Bindable var model: GalleryViewModel

    var body: some View {
        TabView {
            NavigationStack {
                List {
                    Section("First steps") {
                        NavigationLink {
                            OahuMountView(id: model.counterId)
                        } label: {
                            Label("Counter", systemImage: "plus.forwardslash.minus")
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

            WorkspaceBrowser(selection: $model.selection) {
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
                    case .tasks: TaskList(model: model)
                    case .inbox(let id): OahuMountView(id: id)
                    }
                }
                .navigationTitle("Projects")
            }
            .tabItem { Label("Projects", systemImage: "folder") }

            NavigationStack {
                FavoritesGrid(model: model)
            }
            .id(model.selection)
            .tabItem { Label("Favorites", systemImage: "star") }
            .badge(model.favorites.count)
        }
    }
}
