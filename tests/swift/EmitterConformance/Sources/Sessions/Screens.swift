import SwiftUI

// Hand-written, as an app writes its screens: an empty screen for the contract, which its generated screen provider
// names. The session tests make no screen; the provider only has to build.

struct SessionViewModelScreen: View {
    init(model: SessionViewModel) {}

    var body: some View {
        EmptyView()
    }
}
