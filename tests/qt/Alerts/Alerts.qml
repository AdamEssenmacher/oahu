import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

ApplicationWindow {
    id: window
    required property ControlsViewModel alerts

    visible: true
    title: qsTr("Alerts")
    width: 430
    height: content.implicitHeight + 48
    minimumWidth: content.implicitWidth + 48
    minimumHeight: content.implicitHeight + 48

    ColumnLayout {
        id: content
        anchors.fill: parent
        anchors.margins: 24
        spacing: 14

        RowLayout {
            Layout.fillWidth: true
            ColumnLayout {
                spacing: 3
                Label {
                    text: qsTr("Alerts")
                    font.pixelSize: 24
                    font.weight: Font.DemiBold
                }
                Label {
                    objectName: "summary"
                    text: window.alerts.summary
                }
            }
            Item { Layout.fillWidth: true }
            Switch {
                objectName: "enabledSwitch"
                Layout.fillWidth: false
                Accessible.name: qsTr("Enable alerts")
                checked: window.alerts.enabled
                enabled: window.alerts.allowed
                onToggled: window.alerts.editEnabled(checked)
            }
        }

        ToolSeparator {
            orientation: Qt.Horizontal
            Layout.fillWidth: true
        }

        Button {
            visible: !window.alerts.allowed
            text: qsTr("Allow alerts")
            onClicked: window.alerts.grant()
        }

        GridLayout {
            Layout.fillWidth: true
            enabled: window.alerts.enabled
            columns: 2
            columnSpacing: 22
            rowSpacing: 14

            Label { text: qsTr("Frequency") }
            ComboBox {
                objectName: "frequency"
                Layout.fillWidth: true
                model: [qsTr("Daily"), qsTr("Weekly")]
                currentIndex: window.alerts.frequency === "Weekly" ? 1 : 0
                onActivated: window.alerts.editFrequency(currentIndex === 1 ? "Weekly" : "Daily")
            }

            Label { text: qsTr("Volume") }
            RowLayout {
                Layout.fillWidth: true
                Slider {
                    objectName: "volume"
                    Layout.fillWidth: true
                    from: 0
                    to: window.alerts.limit
                    stepSize: 5
                    value: window.alerts.volume
                    onMoved: window.alerts.editVolume(value)
                }
                Label { text: qsTr("%1%").arg(window.alerts.volume) }
            }

            Label { text: qsTr("Repeats") }
            SpinBox {
                objectName: "repeats"
                from: 1
                to: 5
                value: window.alerts.repeats
                onValueModified: window.alerts.editRepeats(value)
            }
        }

        Button {
            Layout.alignment: Qt.AlignRight
            text: qsTr("Reset")
            onClicked: window.alerts.reset()
        }
    }
}
