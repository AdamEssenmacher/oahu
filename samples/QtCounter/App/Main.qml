import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

ApplicationWindow {
    id: window
    required property CounterViewModel counter
    visible: true
    title: qsTr("Oahu Counter")
    width: 360
    height: 300
    minimumWidth: 290
    minimumHeight: 240

    ColumnLayout {
        anchors.centerIn: parent
        spacing: 16
        Label {
            Layout.alignment: Qt.AlignHCenter
            text: qsTr("Current count")
            font.pixelSize: 18
        }
        Label {
            id: value
            Layout.alignment: Qt.AlignHCenter
            text: window.counter.count.toString()
            font.pixelSize: 72
            font.weight: Font.DemiBold
        }
        RowLayout {
            spacing: 12
            Button {
                id: reset
                text: qsTr("Reset")
                onClicked: window.counter.reset()
            }
            Button {
                id: increment
                text: qsTr("Increment")
                highlighted: true
                onClicked: window.counter.increment()
            }
        }
    }

    // Exercise the actual controls and the returned C# state without Qt Test.
    Timer {
        running: Qt.application.arguments.includes("--check")
        interval: 250
        onTriggered: {
            const initial = value.text
            increment.click()
            const next = value.text
            reset.click()
            console.info("Counter", initial, next, value.text)
            Qt.exit(initial === "41" && next === "42" && value.text === "41" ? 0 : 1)
        }
    }
}
