import SwiftUI

struct WorkspaceBrowser<Content: View>: View {
    @Binding var selection: Workspace
    @ViewBuilder let content: () -> Content
    @Environment(\.horizontalSizeClass) private var sizeClass
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(ProjectNavigation.self) private var navigation
    @GestureState private var translation: CGFloat = 0

    var body: some View {
        @Bindable var navigation = navigation
        if sizeClass == .regular {
            NavigationSplitView {
                workspaces
            } detail: {
                NavigationStack(path: $navigation.path) { content() }
            }
            .navigationSplitViewStyle(.balanced)
        } else {
            GeometryReader { geometry in
                let width = max(1, min(320, geometry.size.width * 0.82))
                let offset = min(0, max(-width, (navigation.drawerOpen ? 0 : -width) + translation))
                ZStack(alignment: .leading) {
                    NavigationStack(path: $navigation.path) {
                        content()
                            .toolbar {
                                ToolbarItem(placement: .topBarLeading) {
                                    Button("Workspaces", systemImage: "sidebar.left") { navigation.drawerOpen = true }
                                }
                            }
                            .overlay(alignment: .leading) {
                                Color.clear.frame(width: 20)
                                    .contentShape(Rectangle())
                                    .gesture(drag(width))
                                    .accessibilityHidden(true)
                            }
                    }
                    .accessibilityHidden(navigation.drawerOpen)
                    if navigation.drawerOpen || translation > 0 {
                        Color.black.opacity(0.25 * (1 + offset / width))
                            .ignoresSafeArea()
                            .onTapGesture { navigation.drawerOpen = false }
                            .accessibilityHidden(true)
                    }
                    NavigationStack {
                        workspaces
                            .toolbar {
                                Button("Close", systemImage: "xmark") { navigation.drawerOpen = false }
                            }
                    }
                    .frame(width: width)
                    .offset(x: offset)
                    .simultaneousGesture(drag(width))
                    .accessibilityHidden(!navigation.drawerOpen)
                    .accessibilityAction(.escape) { navigation.drawerOpen = false }
                }
                .animation(reduceMotion ? nil : .snappy, value: navigation.drawerOpen)
            }
            .onDisappear { navigation.drawerOpen = false }
        }
    }

    private func drag(_ width: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 12)
            .updating($translation) { value, state, _ in state = value.translation.width }
            .onEnded { value in
                if abs(value.translation.width) > width / 3 {
                    navigation.drawerOpen = value.translation.width > 0
                }
            }
    }

    private var workspaces: some View {
        List(Workspace.allCases, id: \.self) { item in
            Button {
                selection = item
                navigation.drawerOpen = false
            } label: {
                HStack {
                    Label(item == .studio ? "Studio" : "Home",
                          systemImage: item == .studio ? "paintpalette" : "house")
                    Spacer()
                    if selection == item { Image(systemName: "checkmark").accessibilityHidden(true) }
                }
                .contentShape(Rectangle())
            }
            .accessibilityAddTraits(selection == item ? .isSelected : [])
        }
        .navigationTitle("Workspaces")
    }
}
