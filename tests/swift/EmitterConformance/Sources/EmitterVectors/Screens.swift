import SwiftUI

// Hand-written, as an app writes its screens: an empty screen for each contract, which the contract's generated
// screen provider names. The conformance tests make no screen; the provider only has to build.

struct HostileScreen: View {
    init(model: Hostile) {}

    var body: some View {
        EmptyView()
    }
}

struct NamesScreen: View {
    init(model: Names) {}

    var body: some View {
        EmptyView()
    }
}

struct WireValuesScreen: View {
    init(model: WireValues) {}

    var body: some View {
        EmptyView()
    }
}

struct CatalogScreen: View {
    init(model: Catalog) {}

    var body: some View {
        EmptyView()
    }
}

struct KeyValueObservingPublisherScreen: View {
    init(model: KeyValueObservingPublisher) {}

    var body: some View {
        EmptyView()
    }
}
