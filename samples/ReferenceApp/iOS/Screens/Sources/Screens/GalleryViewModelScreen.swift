import OahuSwiftUI
import SwiftUI

struct GalleryViewModelScreen: View {
    @Bindable var model: GalleryViewModel

    @State private var showingFilters = false
    @State private var favoritesOnly = false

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
                }
                .navigationTitle("Explore")
            }
            .tabItem { Label("Explore", systemImage: "safari") }

            WorkspaceBrowser(selection: $model.selection) {
                List {
                    NavigationLink {
                        List {
                            if !favoritesOnly || model.isFavorite {
                                taskLink
                            } else {
                                ContentUnavailableView("No matching tasks", systemImage: "line.3.horizontal.decrease.circle")
                            }
                        }
                        .navigationTitle(model.project)
                        .toolbar {
                            Button("Filters", systemImage: "line.3.horizontal.decrease.circle") {
                                showingFilters = true
                            }
                        }
                        .sheet(isPresented: $showingFilters) {
                            NavigationStack {
                                Form { Toggle("Favorites only", isOn: $favoritesOnly) }
                                    .navigationTitle("Filters")
                                    .navigationBarTitleDisplayMode(.inline)
                                    .toolbar { Button("Done") { showingFilters = false } }
                            }
                            .presentationDetents([.medium, .large])
                        }
                    } label: {
                        Label(model.project, systemImage: "folder")
                    }
                }
                .navigationTitle("Projects")
            }
            .tabItem { Label("Projects", systemImage: "folder") }

            NavigationStack {
                List {
                    if model.isFavorite { taskLink }
                }
                .overlay {
                    if !model.isFavorite {
                        ContentUnavailableView("No favorites", systemImage: "star",
                            description: Text("Open a project task and add it to Favorites."))
                    }
                }
                .navigationTitle("Favorites")
            }
            .id(model.selection)
            .tabItem { Label("Favorites", systemImage: "star") }
            .badge(model.isFavorite ? 1 : 0)
        }
    }

    private var taskLink: some View {
        NavigationLink {
            OahuMountView(id: model.taskId)
        } label: {
            Label(model.taskTitle, systemImage: model.isFavorite ? "star.fill" : "doc.text")
        }
    }
}
