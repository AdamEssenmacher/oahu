import SwiftUI

// Hand-written, as an app writes its screens: an empty screen for each contract, which the contract's generated
// screen provider names. The conformance tests make no screen; the provider only has to build.

struct PreviewScreen: View {
    init(model: Preview) {}

    var body: some View {
        EmptyView()
    }
}
