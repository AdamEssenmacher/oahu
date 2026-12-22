#if os(iOS)
@testable import OahuSwiftUI
import Testing
import UIKit

/// `SettledText` with UIKit's text fields in two windows, found through `EditingInput.shared`. Each window keeps its
/// own first responder, and UIKit posts no new begin-editing notification on a return to a window.
///
/// The fields are UIKit's own and not SwiftUI's: a key put in a SwiftUI field here does not reach its binding, as this
/// test process has no application to send the control's action. So the test does what an edit does, in its order: the
/// text changes, the binding is set, and the field posts its change.
@MainActor
struct TwoWindowTests {
    /// A view over a field in a window of its own, with a view model that answers in upper case.
    @available(iOS 17, *)
    @MainActor
    private final class Pane {
        let window = UIWindow(frame: CGRect(x: 0, y: 0, width: 320, height: 480))
        let field = UITextField(frame: CGRect(x: 0, y: 0, width: 200, height: 40))
        let settled = SettledText()
        var value = ""
        private var due: [@MainActor () -> Void] = []
        private var turnEnd: [@MainActor () -> Void] = []

        init() {
            settled.schedule = { [unowned self] _, body in due.append(body) }
            settled.nextTurn = { [unowned self] body in turnEnd.append(body) }
            let root = UIViewController()
            root.view.addSubview(field)
            window.rootViewController = root
            window.makeKeyAndVisible()
        }

        func close() {
            field.resignFirstResponder()
            window.isHidden = true
        }

        var caret: Int? {
            field.selectedTextRange.map { field.offset(from: field.beginningOfDocument, to: $0.start) }
        }

        func putText(_ text: String, caret: Int) {
            field.text = text
            guard let position = field.position(from: field.beginningOfDocument, offset: caret) else { return }
            field.selectedTextRange = field.textRange(from: position, to: position)
        }

        /// The user's edit gives the field `text` with the caret at `caret`; then the hold ends, and the field is
        /// written with the answer, as SwiftUI writes it.
        func edit(_ text: String, caret: Int) {
            putText(text, caret: caret)
            settled.set(text, read: { value }, propose: { value = $0.uppercased() })
            NotificationCenter.default.post(name: UITextField.textDidChangeNotification, object: field)
            for body in turnEnd { body() }
            turnEnd = []
            let holds = due
            due = []
            for body in holds { body() }
            field.text = settled.read(value)
        }
    }

    // raf:c56c7084c8: focus A, focus B, return to A and type; then B ends, and type in A again. Each time the caret
    // stays where the key left it, which only a view that took A as its field sees to: the write of the answer puts
    // it at the end. B holds the very text A sets, so both are candidates, and B is left alone.
    @available(iOS 17, *)
    @Test func theFieldTypedIntoIsFoundAfterAReturnToItsWindow() {
        let a = Pane()
        let b = Pane()
        defer {
            a.close()
            b.close()
        }
        a.window.makeKey()
        #expect(a.field.becomeFirstResponder())
        b.window.makeKey()
        #expect(b.field.becomeFirstResponder())
        b.putText("AbC", caret: 1)

        a.window.makeKey()
        #expect(a.field.becomeFirstResponder())
        #expect(a.field.isFirstResponder && b.field.isFirstResponder)
        a.edit("AbC", caret: 2)
        #expect(a.field.text == "ABC")
        #expect(a.caret == 2)
        #expect(b.field.text == "AbC")
        #expect(b.caret == 1)

        a.settled.reset()
        #expect(b.field.resignFirstResponder())
        a.edit("ABdC", caret: 3)
        #expect(a.field.text == "ABDC")
        #expect(a.caret == 3)
    }
}
#endif
