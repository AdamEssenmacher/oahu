pragma ComponentBehavior: Bound
import QtQuick

Window {
    id: window
    required property SessionViewModel session
    property string pending
    property bool receivedRow: false
    property bool receivedNotice: false
    property bool receivedPing: false

    visible: true
    width: 100
    height: 100

    ListView {
        anchors.fill: parent
        model: window.session.entries
        delegate: Text {
            required property string key
            required property var item
            text: key + item.text
            Component.onCompleted: window.receivedRow = key === "a" && item.text === "first"
        }
    }

    Connections {
        target: window.session
        function onNotices(value: var): void {
            window.receivedNotice = value.$case === "Saved" && value.name === window.session.title
        }
        function onPings(): void {
            window.receivedPing = true
        }
        function onCompleted(id: string): void {
            if (id !== window.pending || !window.receivedRow || !window.receivedNotice || !window.receivedPing)
                throw new Error("Unexpected completion or missing events")
            window.session.choose("Dark")
            window.session.load({ text: window.session.title, limit: 3 })
            window.close()
        }
    }

    function exercise(): void {
        if (session.level.total !== "9223372036854775807" || session.level.took !== "-9223372036854775808")
            throw new Error("Lost precision in a 64-bit value")
        session.collectNotices()
        session.collectPings()
        session.editTitle(" " + session.level.total + " ")
        if (session.title !== session.level.total)
            throw new Error("Edit did not settle")
        session.choose(null)
        session.reset()
        session.fail()
        if (session.awaitLoad({ text: session.title, limit: 1 }) !== "")
            throw new Error("A synchronous result still has a pending call")
        pending = session.awaitLoad({ text: session.title, limit: 2 })
        if (!pending)
            throw new Error("Missing pending call")
        session.cancelCall(pending)
        session.cancelCall(pending)
    }

    Component.onCompleted: Qt.callLater(exercise)
}
