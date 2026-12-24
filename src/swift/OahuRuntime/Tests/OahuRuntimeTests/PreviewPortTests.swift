import Foundation
@testable import OahuRuntime
import Testing

/// A preview port whose stop logs and returns, so the test can look at what happened. A connection created with
/// `OahuConnection(previewPort:)` stops the same way.
@MainActor
func previewPort(_ log: ConnectionLog) -> OahuPreviewPort {
    OahuPreviewPort(stop: { log.add("stop \($0)") })
}

extension TasksModel {
    /// What the fixture's `preview(…)` factory does, on a port the test made.
    static func preview(
        on port: OahuPreviewPort, title: String = "Inbox", tasks: [TaskRow] = rows("a", "b")
    ) -> (TasksModel, Preview) {
        let preview = Preview(port)
        preview.setTitle(title)
        preview.setTasks(tasks)
        return (TasksModel(connection: OahuConnection(previewPort: port)), preview)
    }
}

@MainActor
@Suite(.timeLimit(.minutes(1)))
struct PreviewPortTests {
    let log = ConnectionLog()

    // MARK: Standing a model up

    @Test func theFactoryStandsTheModelUpFromItsValues() {
        let model = TasksModel.preview(title: "Inbox", tasks: rows("a", "b"))
        #expect(model.title == "Inbox")
        #expect(Array(model.tasks) == rows("a", "b"))
        #expect(!model.connection.isClosed)
    }

    @Test func eachSubscribeIsAnsweredWithItsReplayWithinTheCall() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(7) }
        port.setRows(2, rows("a"), writeRow: TaskRow.write)
        let connection = OahuConnection(previewPort: port)
        #expect(connection.openIntState(0).initial == 7)
        #expect(Array(connection.openTasks(2).initial) == rows("a"))
        // An events stream has no replay, and needs none.
        _ = connection.openIntEvents(1)
        #expect(port.reportedFault == nil)
        #expect(log.all.isEmpty)
    }

    @Test func anEmptyListIsReplayedAsAClear() {
        let (model, _) = TasksModel.preview(on: previewPort(log), tasks: [])
        #expect(model.tasks.isEmpty)
        #expect(log.all.isEmpty)
    }

    @Test func aStreamGivenNoValueIsAFaultNamingTheStream() {
        let port = previewPort(log)
        let connection = OahuConnection(previewPort: port)
        connection.open(stream: 4, requiresReplay: true, handler: StreamHandler(decode: { _ in {} }))
        #expect(port.reportedFault == "Stream 4 received no current value during subscribe.")
        #expect(log.all == ["stop Stream 4 received no current value during subscribe."])
        #expect(connection.isClosed)
    }

    // MARK: Driving it

    @Test func aNewStateValueReachesTheModelThroughTheSink() {
        let (model, preview) = TasksModel.preview(on: previewPort(log))
        preview.setTitle("Done")
        #expect(model.title == "Done")
        preview.setTitle("Done")
        #expect(model.title == "Done")
        #expect(log.all.isEmpty)
    }

    @Test func anOccurrenceReachesTheFirstCollectorAndEachLaterOne() async {
        let (model, preview) = TasksModel.preview(on: previewPort(log))
        // Before any collector: held for the first.
        preview.emitMessage("one")
        var first = model.messages.makeAsyncIterator()
        #expect(await first.next() == "one")
        var second = model.messages.makeAsyncIterator()
        preview.emitMessage("two")
        #expect(await first.next() == "two")
        #expect(await second.next() == "two")
        #expect(log.all.isEmpty)
    }

    @Test func anAcceptedBatchReachesTheModelAsOneChange() {
        let port = previewPort(log)
        port.setRows(2, rows("a", "b"), writeRow: TaskRow.write)
        let connection = OahuConnection(previewPort: port)
        let model = ListModel(connection.openTasks(2))
        port.updateRows(
            2, [.insert(index: 2, item: TaskRow("c")), .move(from: 0, to: 2), .replace(index: 0, item: TaskRow("b", "B"))])
        #expect(model.seen == [[TaskRow("b", "B"), TaskRow("c"), TaskRow("a")]])
        #expect(port.rows(of: 2, as: TaskRow.self) == model.current)
        #expect(log.all.isEmpty)
        withExtendedLifetime(connection) {}
    }

    @Test func newRowsWhileSubscribedReplaceTheRowsInOneBatch() {
        let (model, preview) = TasksModel.preview(on: previewPort(log))
        preview.setTasks(rows("x", "a"))
        #expect(Array(model.tasks) == rows("x", "a"))
        #expect(log.all.isEmpty)
    }

    @Test func aRefusedBatchIsDeliveredSoTheConnectionRefusesAndReportsIt() {
        let port = previewPort(log)
        let (model, preview) = TasksModel.preview(on: port)
        preview.updateTasks([.remove(index: 0), .insert(index: 0, item: TaskRow("b"))])
        let report = "Stream 2 refused a message: Batch operation at position 1 failed with list size 1. Insert repeats an existing key."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        // Neither the screen nor the port applied any of it.
        #expect(Array(model.tasks) == rows("a", "b"))
        #expect(port.rows(of: 2, as: TaskRow.self) == rows("a", "b"))
        #expect(model.connection.isClosed)
    }

    @Test func aRefusedBatchTheWriterCannotWriteIsReportedByThePortInTheSameWords() {
        let port = previewPort(log)
        let (model, preview) = TasksModel.preview(on: port)
        preview.updateTasks([.insert(index: 2, item: TaskRow("c")), .remove(index: -1)])
        let report = "Stream 2 refused a message: Batch operation at position 1 failed with list size 3. Remove index -1 is out of range."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(Array(model.tasks) == rows("a", "b"))
        #expect(port.rows(of: 2, as: TaskRow.self) == rows("a", "b"))
    }

    @Test func aRefusedBatchForAStreamNotSubscribedIsReportedByThePortAndKeepsItsRows() {
        let port = previewPort(log)
        port.setRows(2, rows("a", "b"), writeRow: TaskRow.write)
        port.updateRows(2, [.insert(index: 2, item: TaskRow("c")), .replace(index: 5, item: TaskRow("x"))])
        let report = "Stream 2 refused a message: Batch operation at position 1 failed with list size 3. Replace index 5 is out of range."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(port.rows(of: 2, as: TaskRow.self) == rows("a", "b"))
    }

    @Test func aResubscribeReplaysTheRowsAfterEveryAcceptedBatch() {
        let port = previewPort(log)
        port.setRows(2, rows("a"), writeRow: TaskRow.write)
        let connection = OahuConnection(previewPort: port)
        _ = connection.openTasks(2)
        port.updateRows(2, [.insert(index: 1, item: TaskRow("b"))])
        connection.unsubscribe(2)
        // Kept for the next subscribe while nothing is subscribed.
        port.updateRows(2, [ListOp<TaskRow>.remove(index: 0)])
        #expect(Array(connection.openTasks(2).initial) == rows("b"))
        #expect(log.all.isEmpty)
    }

    // MARK: Members

    @Test func aMemberIsRecordedAndItsAnswerArrivesBeforeTheCallReturns() async {
        var preview: TasksModel.Preview?
        var count = 1
        let model = TasksModel.preview(title: "Inbox", tasks: rows("a")) { configured in
            preview = configured
            configured.onAdd { preview, title in
                preview.updateTasks([.insert(index: count, item: TaskRow(title))])
                count += 1
                preview.emitMessage("Added \(title)")
            }
        }
        var messages = model.messages.makeAsyncIterator()
        model.add(title: "b")
        #expect(Array(model.tasks) == rows("a", "b"))
        #expect(preview?.addCalls == ["b"])
        model.add(title: "c")
        #expect(Array(model.tasks) == rows("a", "b", "c"))
        #expect(preview?.addCalls == ["b", "c"])
        #expect(await model.messages.next(&messages, count: 2) == ["Added b", "Added c"])
    }

    @Test func eachCallKeepsItsMemberAndArgumentBytesAndReadsBackTyped() throws {
        let port = previewPort(log)
        let (model, _) = TasksModel.preview(on: port)
        model.add(title: "hi")
        #expect(port.calls == [OahuPreviewCall(member: 0, argument: [2, 0x68, 0x69])])
        #expect(try port.calls[0].read(TasksModel.readAddArgument) == "hi")
        #expect(throws: OahuFormatError(reason: .leftoverBytes, offset: 0)) {
            try port.calls[0].read { _ throws(OahuFormatError) in () }
        }
    }

    @Test func aMemberWithNoValueIsAnswered() {
        let port = previewPort(log)
        let connection = OahuConnection(previewPort: port)
        var ran = 0
        port.on(3) { _ in ran += 1 }
        connection.run(3) { _ in }
        #expect(ran == 1)
        #expect(port.calls == [OahuPreviewCall(member: 3, argument: [])])
    }

    @Test func anArgumentThatDoesNotDecodeIsAFault() {
        let port = previewPort(log)
        let (model, _) = TasksModel.preview(on: port)
        var ran = false
        port.on(0) { _ in ran = true }
        model.add(title: "x")
        let report = "Member 0 has an argument that does not decode: leftoverBytes at byte 0."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(!ran)
        // The port does nothing more after a fault.
        model.add(title: "y")
        #expect(port.calls.count == 1)
    }

    @Test func aWriterThatCallsThePortIsAFault() {
        let port = previewPort(log)
        port.setState(0) { [port] writer throws(OahuWriteError) in
            port.emit(1) { $0.writeInt(1) }
            writer.writeInt(1)
        }
        let report = "The preview called the port, emitting on stream 1, from inside stream 0's writer."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
    }

    @Test func aValueTheWireFormatRefusesIsAFault() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in try writer.writeCount(-1) }
        let report = "Stream 0 has a value the wire format refuses: negativeCount."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
    }

    // MARK: After unsubscribe and close

    @Test func afterUnsubscribeTheStreamReceivesNothing() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        let connection = OahuConnection(previewPort: port)
        let opened = connection.openIntState(0)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        let events = connection.openIntEvents(1)
        connection.unsubscribe(0)
        connection.unsubscribe(1)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(2) }
        var wrote = false
        port.emit(1) { writer throws(OahuWriteError) in
            wrote = true
            writer.writeInt(3)
        }
        #expect(changes.isEmpty)
        #expect(!wrote)
        #expect(port.reportedFault == nil)
        #expect(log.all.isEmpty)
        _ = events
    }

    @Test func afterCloseDrivingThePortChangesNothing() async {
        let port = previewPort(log)
        let (model, preview) = TasksModel.preview(on: port)
        var messages = model.messages.makeAsyncIterator()
        model.close()
        preview.setTitle("Later")
        preview.emitMessage("Later")
        preview.updateTasks([.insert(index: 2, item: TaskRow("c"))])
        model.add(title: "x")
        #expect(model.title == "Inbox")
        #expect(Array(model.tasks) == rows("a", "b"))
        #expect(await messages.next() == nil)
        #expect(port.calls.isEmpty)
        #expect(port.reportedFault == nil)
        #expect(log.all.isEmpty)
    }

    // MARK: Lifetime

    @Test func theConnectionAloneKeepsThePortAliveWithoutACycle() {
        weak var weakModel: TasksModel?
        weak var weakConnection: OahuConnection?
        weak var weakPort: OahuPreviewPort?
        var model: TasksModel?
        var preview: TasksModel.Preview?
        autoreleasepool {
            let port = OahuPreviewPort()
            let made = TasksModel.preview(on: port)
            model = made.0
            preview = made.1
            weakModel = made.0
            weakConnection = made.0.connection
            weakPort = port
        }
        #expect(weakPort != nil)
        // The port is still connected: what it is given reaches the model.
        preview?.setTitle("Later")
        #expect(model?.title == "Later")
        autoreleasepool { model = nil }
        #expect(weakModel == nil)
        #expect(weakConnection == nil)
        #expect(weakPort == nil)
        // The handle holds the port weakly, so it does nothing now.
        preview?.setTitle("Gone")
    }

    @Test func twoPreviewsAtOnceShareNothing() {
        let (first, firstPreview) = TasksModel.preview(on: previewPort(log), title: "One", tasks: rows("a"))
        let (second, secondPreview) = TasksModel.preview(on: previewPort(log), title: "Two", tasks: rows("x"))
        firstPreview.setTitle("One more")
        secondPreview.updateTasks([.insert(index: 1, item: TaskRow("y"))])
        first.add(title: "z")
        #expect(first.title == "One more")
        #expect(second.title == "Two")
        #expect(Array(first.tasks) == rows("a"))
        #expect(Array(second.tasks) == rows("x", "y"))
        #expect(firstPreview.addCalls == ["z"])
        #expect(secondPreview.addCalls.isEmpty)
    }

    // MARK: Equal values

    @Test func anEqualStateValueIsNotDeliveredAgain() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        let connection = OahuConnection(previewPort: port)
        let opened = connection.openIntState(0)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        for value: Int32 in [1, 2, 2, 1] {
            port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(value) }
        }
        #expect(changes == [2, 1])
        #expect(log.all.isEmpty)
    }

    @Test func zeroAndNegativeZeroHaveDifferentBytesSoTheChangeIsDelivered() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeDouble(0.0) }
        let connection = OahuConnection(previewPort: port)
        let opened = connection.openState(0) { reader throws(OahuFormatError) in try reader.readDouble() }
        var changes: [FloatingPointSign] = []
        opened.onChange { changes.append($0.sign) }
        port.setState(0) { writer throws(OahuWriteError) in writer.writeDouble(-0.0) }
        #expect(changes == [.minus])
    }

    @Test func anOccurrenceEqualToTheLastIsDelivered() async {
        let (model, preview) = TasksModel.preview(on: previewPort(log))
        preview.emitMessage("same")
        preview.emitMessage("same")
        var messages = model.messages.makeAsyncIterator()
        #expect(await model.messages.next(&messages, count: 2) == ["same", "same"])
    }

    // MARK: The port's own faults

    @Test func aSecondConnectionIsItsOwnFaultAndTheFirstScreenGoesOn() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        let first = OahuConnection(previewPort: port)
        let opened = first.openIntState(0)
        var changes: [Int32] = []
        opened.onChange { changes.append($0) }
        let second = OahuConnection(previewPort: port)
        let report = "A preview port belongs to one screen, and it is already connected."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        // The screen that connected second broke the rule, so it is the one stopped, once.
        #expect(!first.isClosed)
        #expect(second.isClosed)
        // The port still serves the first screen.
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(2) }
        first.run(3) { writer throws(OahuWriteError) in writer.writeInt(4) }
        #expect(changes == [2])
        #expect(port.calls == [OahuPreviewCall(member: 3, argument: [8])])
        #expect(log.all == ["stop \(report)"])
    }

    @Test func theFirstScreensFaultDuringARejectionStillStopsThePort() {
        // The first connection faults from another thread while the second is being rejected: inside its stop.
        final class First: @unchecked Sendable { var connection: OahuConnection? }
        let first = First()
        let log = log
        let port = OahuPreviewPort(stop: { message in
            log.add("stop \(message)")
            guard message.hasPrefix("A preview port belongs"), let connection = first.connection else { return }
            let done = DispatchSemaphore(value: 0)
            Thread {
                let bytes: [UInt8] = [2]
                bytes.withUnsafeBytes { connection.receive(0, bytes: $0.baseAddress, length: $0.count) }
                done.signal()
            }.start()
            done.wait()
        })
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        first.connection = OahuConnection(previewPort: port)
        _ = first.connection?.openIntState(0)
        let second = OahuConnection(previewPort: port)
        let rejection = "A preview port belongs to one screen, and it is already connected."
        let offMain = "Stream 0 arrived off the main thread."
        #expect(log.all == ["stop \(rejection)", "stop \(offMain)"])
        #expect(port.reportedFault == rejection)
        #expect(first.connection?.isClosed == true)
        #expect(second.isClosed)
        // The port's own screen faulted, so the port does nothing more.
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(2) }
        port.run(3, bytes: nil, length: 0)
        #expect(port.stateBytes(of: 0) == [2])
        #expect(port.calls.isEmpty)
    }

    @Test func anArgumentReleasedAfterItsDecodeFailsIsNotCodeInsideTheReader() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(0) }
        let connection = OahuConnection(previewPort: port)
        var ran = false
        port.on(3, read: { [port, log] reader throws(OahuFormatError) -> Witness in
            _ = try reader.readInt()
            return Witness(port, log)
        }, perform: { _, _ in ran = true })
        connection.run(3) { writer throws(OahuWriteError) in
            writer.writeInt(1)
            writer.writeInt(2)
        }
        let report = "Member 3 has an argument that does not decode: leftoverBytes at byte 1."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)", "released"])
        #expect(!ran)
    }

    @Test(arguments: [
        ("state on rows", "Stream 2 is a keyed list, so it has rows, not a state value."),
        ("rows on state", "Stream 0 is a state, so it has a value, not rows."),
        ("update a state", "Stream 0 is a state, so it has a value, not rows."),
        ("emit on state", "Stream 0 has a current value, so it is not an events stream."),
        ("update no rows", "Stream 5 has no rows to update: give its rows first."),
        ("other row type", "Stream 2 holds rows of another type than OtherRow."),
    ])
    func aStreamUsedAsTheWrongKindIsAFault(_ misuse: String, _ report: String) {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        port.setRows(2, rows("a"), writeRow: TaskRow.write)
        switch misuse {
        case "state on rows": port.setState(2) { writer throws(OahuWriteError) in writer.writeInt(1) }
        case "rows on state": port.setRows(0, rows("a"), writeRow: TaskRow.write)
        case "update a state": port.updateRows(0, [ListOp<TaskRow>.clear])
        case "emit on state": port.emit(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        case "update no rows": port.updateRows(5, [ListOp<TaskRow>.clear])
        default: port.updateRows(2, [.insert(index: 1, item: OtherRow(key: "b"))])
        }
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(port.stateBytes(of: 0) == [2])
        #expect(port.rows(of: 2, as: TaskRow.self) == rows("a"))
    }

    @Test func aRunWithNullBytesIsAFault() {
        let port = previewPort(log)
        port.run(3, bytes: nil, length: 2)
        let report = "Member 3 ran with null bytes or a negative length, 2."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(port.calls.isEmpty)
    }

    @Test func rowsTheWireFormatRefusesAtReplayAreOneFaultAndOneStop() {
        let port = previewPort(log)
        var writes = 0
        port.setRows(2, rows("a"), writeRow: { (writer: inout OahuWriter, row: TaskRow) throws(OahuWriteError) in
            writes += 1
            if writes > 1 { try writer.writeCount(-1) }
            try TaskRow.write(&writer, row)
        })
        let connection = OahuConnection(previewPort: port)
        connection.open(stream: 2, requiresReplay: true, handler: StreamHandler(decode: { _ in {} }))
        let report = "Stream 2 has rows the wire format refuses: negativeCount."
        #expect(port.reportedFault == report)
        // The port's fault went through the connection, which is stopped once and raises no fault of its own.
        #expect(log.all == ["stop \(report)"])
        #expect(connection.isClosed)
    }

    @Test func aRowWriterThatCallsThePortDuringAReplayIsAFault() {
        let port = previewPort(log)
        var writes = 0
        port.setRows(2, rows("a"), writeRow: { [port] (writer: inout OahuWriter, row: TaskRow) throws(OahuWriteError) in
            writes += 1
            if writes == 2 { port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) } }
            try TaskRow.write(&writer, row)
        })
        let connection = OahuConnection(previewPort: port)
        var decoded = 0
        connection.open(stream: 2, requiresReplay: true, handler: StreamHandler(decode: { _ in
            decoded += 1
            return {}
        }))
        let report = "The preview called the port, setting stream 0, from inside stream 2's writer."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(decoded == 0)
        #expect(port.stateBytes(of: 0) == nil)
    }

    @Test func aMemberReaderThatCallsThePortIsAFaultAndTheMemberDoesNotRun() {
        let port = previewPort(log)
        let (model, _) = TasksModel.preview(on: port)
        var ran = false
        port.on(0, read: { [port] reader throws(OahuFormatError) in
            port.setState(0) { writer throws(OahuWriteError) in try writer.writeString("Changed") }
            return try reader.readString()
        }, perform: { _, _ in ran = true })
        model.add(title: "x")
        let report = "The preview called the port, setting stream 0, from inside member 0's reader."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(!ran)
        #expect(model.title == "Inbox")
    }

    @Test func aWriterThatCallsThePortChangesNoValueAndDeliversNothing() {
        let port = previewPort(log)
        let (model, _) = TasksModel.preview(on: port)
        let before = port.stateBytes(of: 0)
        port.setState(0) { [port] writer throws(OahuWriteError) in
            port.emit(1) { writer throws(OahuWriteError) in try writer.writeString("x") }
            try writer.writeString("Changed")
        }
        #expect(port.reportedFault == "The preview called the port, emitting on stream 1, from inside stream 0's writer.")
        #expect(port.stateBytes(of: 0) == before)
        #expect(model.title == "Inbox")
    }

    @Test func aSubscribeAfterAFaultDeliversNothing() {
        let port = previewPort(log)
        let sink = RecordingSink()
        port.connect(sink)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(1) }
        port.emit(0) { writer throws(OahuWriteError) in writer.writeInt(2) }
        #expect(port.reportedFault == "Stream 0 has a current value, so it is not an events stream.")
        port.subscribe(0)
        #expect(sink.received.isEmpty)
    }

    @Test func closeReleasesThePortWhileTheModelLives() {
        weak var weakPort: OahuPreviewPort?
        var model: TasksModel?
        autoreleasepool {
            let port = OahuPreviewPort()
            model = TasksModel.preview(on: port).0
            weakPort = port
        }
        #expect(weakPort != nil)
        autoreleasepool { model?.close() }
        #expect(weakPort == nil)
        #expect(model != nil)
    }

    // MARK: Releasing what the preview gave

    @Test func aReplacedRowCodecIsReleasedAfterTheReplacementIsDelivered() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(0) }
        do {
            let witness = Witness(port, log)
            port.setRows(2, rows("a"), writeRow: { (writer: inout OahuWriter, row: TaskRow) throws(OahuWriteError) in
                withExtendedLifetime(witness) {}
                try TaskRow.write(&writer, row)
            })
        }
        let connection = OahuConnection(previewPort: port)
        connection.openIntState(0).onChange { [log] in log.add("state \($0)") }
        let list = ListModel(connection.openTasks(2))
        list.onStore = { [log] in log.add("rows \(Array($0))") }
        port.setRows(2, rows("b"), writeRow: TaskRow.write)
        #expect(log.all == ["rows [b]", "released", "state 9"])
        #expect(port.stateBytes(of: 0) == [18])
        #expect(port.reportedFault == nil)
    }

    @Test func rowsABatchRemovesAreReleasedAfterItIsDelivered() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(0) }
        port.setRows(2, [WitnessRow("a", Witness(port, log)), WitnessRow("b")], writeRow: WitnessRow.write)
        let connection = OahuConnection(previewPort: port)
        connection.openIntState(0).onChange { [log] in log.add("state \($0)") }
        let list = ListModel(connection.openList(2, readRow: WitnessRow.read))
        list.onStore = { [log] in log.add("rows \($0.map(\.key))") }
        port.updateRows(2, [ListOp<WitnessRow>.remove(index: 0)])
        #expect(log.all == ["rows [\"b\"]", "released", "state 9"])
        #expect(port.reportedFault == nil)
    }

    @Test func aReplacedHandlerIsReleasedOutsideTheMutation() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(0) }
        do {
            let witness = Witness(port, log)
            port.on(3) { _ in withExtendedLifetime(witness) {} }
        }
        port.on(3) { _ in }
        #expect(log.all == ["released"])
        #expect(port.stateBytes(of: 0) == [18])
        #expect(port.reportedFault == nil)
    }

    @Test func aHandlerThatReplacesItselfIsKeptUntilItReturns() {
        let port = previewPort(log)
        port.setState(0) { writer throws(OahuWriteError) in writer.writeInt(0) }
        let connection = OahuConnection(previewPort: port)
        do {
            let witness = Witness(port, log)
            port.on(3) { [log] port in
                port.on(3) { _ in }
                withExtendedLifetime(witness) {}
                log.add("ran")
            }
        }
        connection.run(3) { _ in }
        #expect(log.all == ["ran", "released"])
        #expect(port.reportedFault == nil)
    }

    // MARK: The row codec

    @Test func aRemoveOnlyBatchKeepsTheRowCodecForTheNextReplay() {
        let port = previewPort(log)
        port.setRows(2, rows("a", "b", "c"), writeRow: TaskRow.write)
        let connection = OahuConnection(previewPort: port)
        _ = connection.openTasks(2)
        port.updateRows(2, [ListOp<TaskRow>.remove(index: 0)])
        connection.unsubscribe(2)
        port.updateRows(2, [.insert(index: 2, item: TaskRow("d"))])
        #expect(Array(connection.openTasks(2).initial) == rows("b", "c", "d"))
        #expect(log.all.isEmpty)
    }

    @Test func aBatchTheRowCodecRefusesIsReportedAsABatch() {
        let port = previewPort(log)
        port.setRows(2, rows("a"), writeRow: { (writer: inout OahuWriter, row: TaskRow) throws(OahuWriteError) in
            if row.title == "bad" { try writer.writeCount(-1) }
            try TaskRow.write(&writer, row)
        })
        port.updateRows(2, [.insert(index: 1, item: TaskRow("b", "bad"))])
        let report = "Stream 2 has a batch the wire format refuses: negativeCount."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(port.rows(of: 2, as: TaskRow.self) == rows("a"))
    }

    // MARK: Calls from inside preview code

    @Test(arguments: [
        "subscribing stream 2", "unsubscribing stream 2", "answering member 3", "connecting a screen",
        "setting stream 5", "updating stream 2", "running member 3",
    ])
    func everyEntryFromInsideAWriterIsAFault(_ action: String) {
        let port = previewPort(log)
        port.setRows(2, rows("a"), writeRow: TaskRow.write)
        let connection = OahuConnection(previewPort: port)
        let target = ConnectionLog()
        port.setState(0) { [port] writer throws(OahuWriteError) in
            switch action {
            case "subscribing stream 2":
                connection.open(stream: 2, requiresReplay: false, handler: StreamHandler(decode: { _ in
                    target.add("replayed")
                    return {}
                }))
            case "unsubscribing stream 2": port.unsubscribe(2)
            case "answering member 3": port.on(3) { _ in }
            case "connecting a screen": port.connect(RecordingSink())
            case "setting stream 5": port.setRows(5, rows("x"), writeRow: TaskRow.write)
            case "updating stream 2": port.updateRows(2, [ListOp<TaskRow>.remove(index: 0)])
            default: port.run(3, bytes: nil, length: 0)
            }
            writer.writeInt(1)
        }
        let report = "The preview called the port, \(action), from inside stream 0's writer."
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
        #expect(target.all.isEmpty)
        #expect(port.stateBytes(of: 0) == nil)
        #expect(port.rows(of: 2, as: TaskRow.self) == rows("a"))
        #expect(port.calls.isEmpty)
    }

    @Test func aRefusedBatchTheScreenIgnoresIsReportedByThePort() {
        let port = previewPort(log)
        let sink = RecordingSink()
        port.connect(sink)
        port.setRows(2, rows("a"), writeRow: TaskRow.write)
        port.subscribe(2)
        port.updateRows(2, [.insert(index: 0, item: TaskRow("a"))])
        let report = "Stream 2 refused a message: Batch operation at position 0 failed with list size 1. Insert repeats an existing key."
        #expect(sink.received == [2, 2])
        #expect(port.reportedFault == report)
        #expect(log.all == ["stop \(report)"])
    }

    // MARK: The shipped stop

    #if compiler(>=6.2) && os(macOS)
    @Test func aPreviewFaultStopsWithItsMessageAfterThePortKeepsIt() async {
        let result = await #expect(processExitsWith: .signal(SIGABRT), observing: [\.standardErrorContent]) {
            await MainActor.run {
                let port = OahuPreviewPort()
                port.setState(0) { writer throws(OahuWriteError) in try writer.writeString("Inbox") }
                // No rows for stream 2: its subscribe has no replay.
                _ = TasksModel(connection: OahuConnection(previewPort: port))
            }
        }
        let output = String(decoding: result?.standardErrorContent ?? [], as: UTF8.self)
        #expect(output.contains("Stream 2 received no current value during subscribe."))
    }
    #endif
}


/// A row of another type than `TaskRow`.
struct OtherRow: OahuKeyedRow {
    let key: String

    static func write(_ writer: inout OahuWriter, _ row: OtherRow) throws(OahuWriteError) {
        try writer.writeString(row.key)
    }
}

/// A sink that keeps the stream of each message it receives.
final class RecordingSink: NSObject, OahuSink, @unchecked Sendable {
    var received: [Int32] = []
    func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int) { received.append(stream) }
    func complete(_ call: Int64) {}
}

/// Logs its release, and then sets stream 0 of the port to 9, as an object a preview's codec or handler holds may do
/// in its deinitializer.
final class Witness {
    weak var port: OahuPreviewPort?
    let log: ConnectionLog

    @MainActor
    init(_ port: OahuPreviewPort, _ log: ConnectionLog) {
        self.port = port
        self.log = log
    }

    deinit {
        log.add("released")
        let port = port
        MainActor.assumeIsolated { port?.setState(0) { writer throws(OahuWriteError) in writer.writeInt(9) } }
    }
}

/// A row that may hold a witness, released with the row.
struct WitnessRow: OahuKeyedRow {
    let key: String
    let witness: Witness?

    init(_ key: String, _ witness: Witness? = nil) {
        self.key = key
        self.witness = witness
    }

    static func write(_ writer: inout OahuWriter, _ row: WitnessRow) throws(OahuWriteError) {
        try writer.writeString(row.key)
    }

    static func read(_ reader: inout OahuReader) throws(OahuFormatError) -> WitnessRow {
        WitnessRow(try reader.readString())
    }
}
