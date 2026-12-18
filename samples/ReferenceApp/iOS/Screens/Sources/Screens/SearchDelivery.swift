import SwiftUI

// Simulator acceptance only. Record the known search prefixes, never arbitrary
// input. UIKit can report stale text, so also record what reached the binding.
@Observable
final class SearchDelivery {
#if targetEnvironment(simulator)
    let enabled = ProcessInfo.processInfo.environment["OAHU_CHECK_SEARCH"] == "1"
    var changes = "UIKit"
    var proposals = "Binding"

    func sample(_ text: String) -> String {
        switch text.lowercased() {
        case "m", "ma", "map": return " " + text.lowercased()
        default: return " ?"
        }
    }
#endif

    func observing(_ query: Binding<String>) -> Binding<String> {
#if targetEnvironment(simulator)
        if enabled {
            return Binding(get: { query.wrappedValue }, set: { value in
                query.wrappedValue = value
                if !value.isEmpty && self.proposals.count < 40 {
                    self.proposals += self.sample(value)
                }
            })
        }
#endif
        return query
    }
}

extension View {
    @ViewBuilder
    func reporting(_ delivery: SearchDelivery) -> some View {
#if targetEnvironment(simulator)
        if delivery.enabled {
            accessibilityValue(delivery.changes + " / " + delivery.proposals)
                .onReceive(NotificationCenter.default.publisher(for: UITextField.textDidChangeNotification)) { event in
                    guard let field = event.object as? UISearchTextField, field.isFirstResponder,
                          !field.isSecureTextEntry, delivery.changes.count < 40 else { return }
                    delivery.changes += delivery.sample(field.text ?? "")
                }
        } else {
            self
        }
#else
        self
#endif
    }
}
