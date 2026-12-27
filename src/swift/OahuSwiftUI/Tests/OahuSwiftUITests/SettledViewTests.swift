import Observation
@testable import OahuSwiftUI
import SwiftUI
import Testing

/// Exercise the wrapper in a real SwiftUI hierarchy, including what SwiftUI does before and after a field is drawn.
@MainActor
struct SettledViewTests {
    @MainActor
    private final class Draws {
        var rows: Set<Int> = []
        var width: CGFloat?

        func field(_ index: Int, _ text: Binding<String>) -> some View {
            rows.insert(index)
            return TextField("Row", text: text)
        }
    }

    @available(macOS 14, iOS 17, *)
    @Test(arguments: [false, true])
    func aListDoesNotBuildEveryControlToDiscoverItsRowIdentities(_ keyed: Bool) async {
        let draws = Draws()
        let count = 1_000
        let screen = OahuScreen(onClose: {}) {
            List {
                if keyed {
                    ForEach(0..<count, id: \.self) { index in
                        OahuSettled(.constant("A"), id: index) { draws.field(index, $0) }
                    }
                } else {
                    ForEach(0..<count, id: \.self) { index in
                        OahuSettled(.constant("A")) { draws.field(index, $0) }
                    }
                }
            }
        }
        let stage = Stage(OahuMounts.register(screen))
        #expect(await stage.settle { draws.rows.contains(0) })
        await stage.settle()
        #expect(draws.rows.count < count)
        await stage.tearDown()
        screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @Test func siblingViewsStillUseTheParentsLayout() async {
        let draws = Draws()
        let screen = OahuScreen(onClose: {}) {
            HStack(spacing: 0) {
                OahuSettled(.constant("A"), id: 1) { _ in
                    Color.clear.frame(width: 20, height: 20)
                    Color.clear.frame(width: 40, height: 20)
                }
            }
            .fixedSize()
            .background {
                GeometryReader { bounds in
                    Color.clear.onAppear { draws.width = bounds.size.width }
                }
            }
        }
        let stage = Stage(OahuMounts.register(screen))
        #expect(await stage.settle { draws.width != nil })
        #expect(draws.width == 60)
        await stage.tearDown()
        screen.close()
    }

    @available(macOS 14, iOS 17, *)
    @MainActor
    @Observable
    fileprivate final class Form {
        var target: Int? = 0
        var titles = ["Alpha", "Beta"]
        @ObservationIgnored var left: [String] = []
    }

    @available(macOS 14, iOS 17, *)
    private struct Editor: View {
        let form: Form

        var body: some View {
            if let target = form.target {
                let text = Binding(get: { form.titles[target] }, set: { form.titles[target] = $0 })
                OahuSettled(text, id: target) { shown in
                    TextField("Title", text: shown)
                        .onDisappear {
                            form.left.append(shown.wrappedValue)
                            shown.wrappedValue = "Committed"
                        }
                }
            }
        }
    }

    @available(macOS 14, iOS 17, *)
    @Test func disappearingFieldsCanReadTheirLastValueAndCommitUnlessReplaced() async {
        let form = Form()
        let screen = OahuScreen(onClose: {}) { Editor(form: form) }
        let stage = Stage(OahuMounts.register(screen))
        await stage.settle()
        form.target = 1
        #expect(await stage.settle { form.left == ["Alpha"] })
        #expect(form.titles == ["Alpha", "Beta"])
        form.target = nil
        #expect(await stage.settle { form.left == ["Alpha", "Beta"] })
        #expect(form.titles == ["Alpha", "Committed"])
        await stage.tearDown()
        screen.close()
    }
}
