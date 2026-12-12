#if os(iOS)
import Foundation
import SwiftUI
import Testing
import UIKit
import OahuSwiftUI

/// A list the user can reorder, as an app writes it.
struct OrderList: View {
    let model: OrderModel

    var body: some View {
        List {
            ForEach(model.items) { item in
                Text(item.key)
            }
            .onMoveRow(in: { model.items }) { from, to in model.move(from: from, to: to) }
        }
        .environment(\.editMode, .constant(.active))
    }
}

extension ControllerWindow {
    /// The collection view a SwiftUI list draws with.
    var list: UICollectionView? { find(UICollectionView.self) }
}

@MainActor
struct ListMoveTests {
    // Without a UI-test bundle there is no drag gesture to play. The list's collection view reports the drop to its
    // data source the way a finished drag does, so the test calls the data source directly.
    @Test func aRowDroppedInAListRunsTheMoveMember() async throws {
        let log = MoveLog()
        let model = OrderModel.preview(["a", "b", "c", "d"], answer: log.accepting())
        let window = ControllerWindow(UIHostingController(rootView: OrderList(model: model)))
        #expect(await window.settle { window.list.map { $0.numberOfSections > 0 && $0.numberOfItems(inSection: 0) == 4 } ?? false })
        let view = try #require(window.list)
        let source = try #require(view.dataSource)
        #expect(source.collectionView?(view, canMoveItemAt: IndexPath(item: 0, section: 0)) == true)
        source.collectionView?(view, moveItemAt: IndexPath(item: 0, section: 0), to: IndexPath(item: 2, section: 0))
        #expect(log.moves == [[0, 2]])
        #expect(model.keys == ["b", "c", "a", "d"])
        window.tearDown()
    }
}
#endif
