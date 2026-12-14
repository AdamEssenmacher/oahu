import SwiftUI

struct WorkspaceBrowser<Content: View>: View {
    @Binding var selection: Workspace
    @ViewBuilder let content: () -> Content
    @Environment(\.horizontalSizeClass) private var sizeClass
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var path = NavigationPath()
    @State private var open = false
    @GestureState private var translation: CGFloat = 0

    var body: some View {
        browser.onChange(of: selection) { path = NavigationPath() }
    }

    @ViewBuilder private var browser: some View {
        if sizeClass == .regular {
            NavigationSplitView {
                workspaces
            } detail: {
                NavigationStack(path: $path) { content() }
            }
            .navigationSplitViewStyle(.balanced)
        } else {
            GeometryReader { geometry in
                let width = max(1, min(320, geometry.size.width * 0.82))
                let offset = min(0, max(-width, (open ? 0 : -width) + translation))
                ZStack(alignment: .leading) {
                    NavigationStack(path: $path) {
                        content()
                            .toolbar {
                                ToolbarItem(placement: .topBarLeading) {
                                    Button("Workspaces", systemImage: "sidebar.left") { open = true }
                                }
                            }
                            .overlay(alignment: .leading) {
                                Color.clear.frame(width: 20)
                                    .contentShape(Rectangle())
                                    .gesture(drag(width))
                                    .accessibilityHidden(true)
                            }
                    }
                    .accessibilityHidden(open)
                    if open || translation > 0 {
                        Color.black.opacity(0.25 * (1 + offset / width))
                            .ignoresSafeArea()
                            .onTapGesture { open = false }
                            .accessibilityHidden(true)
                    }
                    NavigationStack {
                        workspaces
                            .toolbar {
                                Button("Close", systemImage: "xmark") { open = false }
                            }
                    }
                    .frame(width: width)
                    .offset(x: offset)
                    .simultaneousGesture(drag(width))
                    .accessibilityHidden(!open)
                    .accessibilityAction(.escape) { open = false }
                }
                .animation(reduceMotion ? nil : .snappy, value: open)
            }
            .onDisappear { open = false }
        }
    }

    private func drag(_ width: CGFloat) -> some Gesture {
        DragGesture(minimumDistance: 12)
            .updating($translation) { value, state, _ in state = value.translation.width }
            .onEnded { value in
                if abs(value.translation.width) > width / 3 {
                    open = value.translation.width > 0
                }
            }
    }

    private var workspaces: some View {
        List(Workspace.allCases, id: \.self) { item in
            Button {
                selection = item
                open = false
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
