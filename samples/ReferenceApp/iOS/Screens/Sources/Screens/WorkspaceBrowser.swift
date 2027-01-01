import SwiftUI

private extension Workspace {
    var title: String { self == .studio ? "Studio" : "Home" }
    var symbol: String { self == .studio ? "paintpalette" : "house" }
}

struct WorkspaceBrowser<Content: View>: View {
    @Binding var selection: Workspace
    @State private var compactColumn = NavigationSplitViewColumn.detail
    @ViewBuilder let content: () -> Content
    @Environment(\.horizontalSizeClass) private var sizeClass
    @Environment(ProjectNavigation.self) private var navigation

    var body: some View {
        let path = Binding(get: { navigation.path }, set: { navigation.systemSetPath($0) })
        NavigationSplitView(preferredCompactColumn: $compactColumn) {
            WorkspaceList(selection: $selection)
                .navigationTitle("Workspaces")
        } detail: {
            NavigationStack(path: path) {
                content()
                    // The compact root already offers workspace selection in the menu.
                    .navigationBarBackButtonHidden(sizeClass == .compact)
                    .toolbar {
                        if sizeClass == .compact {
                            ToolbarItem(placement: .topBarLeading) {
                                workspaceMenu
                            }
                        }
                    }
            }
        }
        .navigationSplitViewStyle(.balanced)
        // Selecting the Projects tab again pops a compact split view to its sidebar. The menu replaces
        // the sidebar there, and nothing in it leads back. The pop ignores a column set while it runs.
        .onChange(of: compactColumn) {
            guard compactColumn != .detail else { return }
            Task { @MainActor in compactColumn = .detail }
        }
    }

    private var workspaceMenu: some View {
        Menu {
            Picker("Workspace", selection: $selection) {
                ForEach(Workspace.allCases, id: \.self) { item in
                    Label(item.title, systemImage: item.symbol).tag(item)
                }
            }
        } label: {
            Label(selection.title, systemImage: "chevron.down")
                .labelStyle(.titleAndIcon)
        }
        .accessibilityIdentifier("workspace.menu")
    }
}

private struct WorkspaceList: View {
    @Binding var selection: Workspace

    var body: some View {
        List(Workspace.allCases, id: \.self) { item in
            Button {
                selection = item
            } label: {
                HStack {
                    Label(item.title, systemImage: item.symbol)
                    Spacer()
                    if selection == item { Image(systemName: "checkmark").accessibilityHidden(true) }
                }
                .contentShape(Rectangle())
            }
            .accessibilityAddTraits(selection == item ? .isSelected : [])
        }
    }
}

// An optional custom presentation. Keep the system Back gesture at the screen edge.
struct WorkspaceDrawer: View {
    @Binding var selection: Workspace
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.layoutDirection) private var direction
    @State private var open = false
    @GestureState private var translation: CGFloat = 0
    @AccessibilityFocusState private var closeFocused: Bool

    var body: some View {
        GeometryReader { geometry in
            let width = min(340, geometry.size.width * 0.85)
            let sign: CGFloat = direction == .rightToLeft ? -1 : 1
            ZStack(alignment: .leading) {
                Form {
                    LabeledContent("Active workspace", value: selection.title)
                    Button("Show workspaces", systemImage: "sidebar.leading") { open = true }
                    Text("Choosing a workspace also changes Projects and Favorites.")
                        .foregroundStyle(.secondary)
                }
                .accessibilityHidden(open)
                if open {
                    Color.black.opacity(0.25)
                        .onTapGesture { open = false }
                        .accessibilityHidden(true)
                    VStack {
                        HStack {
                            Text("Workspaces").font(.headline).accessibilityAddTraits(.isHeader)
                            Spacer()
                            Button("Close", systemImage: "xmark") { open = false }
                                .labelStyle(.iconOnly)
                                .frame(minWidth: 44, minHeight: 44)
                                .accessibilityFocused($closeFocused)
                        }
                        .padding(.horizontal)
                        WorkspaceList(selection: Binding(
                            get: { selection },
                            set: { workspace in
                                selection = workspace
                                open = false
                            }
                        ))
                    }
                    .frame(width: width)
                    .background(.background)
                    .offset(x: reduceMotion ? 0 : sign * min(0, max(-width, translation)))
                    .simultaneousGesture(DragGesture(minimumDistance: 12)
                        .updating($translation) { value, state, _ in state = sign * value.translation.width }
                        .onEnded { if sign * $0.translation.width < -width / 3 { open = false } })
                    .accessibilityAction(.escape) { open = false }
                    .onAppear { closeFocused = true }
                    .transition(reduceMotion ? .identity : .move(edge: .leading))
                }
            }
            .animation(reduceMotion ? nil : .snappy, value: open)
        }
        .navigationTitle("Workspace drawer")
        .navigationBarTitleDisplayMode(.inline)
    }
}
