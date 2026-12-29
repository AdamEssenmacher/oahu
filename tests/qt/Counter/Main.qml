import QtQuick
import QtQuick.Controls as QQC2
import QtQuick.Layouts
import org.kde.kirigami as Kirigami

Kirigami.ApplicationWindow {
    id: window
    required property CounterViewModel model

    visible: true
    title: qsTr("Oahu Counter")
    width: Kirigami.Units.gridUnit * 23
    height: Kirigami.Units.gridUnit * 17
    minimumWidth: Kirigami.Units.gridUnit * 17
    minimumHeight: Kirigami.Units.gridUnit * 12

    pageStack.initialPage: Kirigami.Page {
        title: window.title

        ColumnLayout {
            anchors.centerIn: parent
            spacing: Kirigami.Units.largeSpacing

            Kirigami.Heading {
                objectName: "count"
                Layout.alignment: Qt.AlignHCenter
                text: window.model.count.toString()
                font.pointSize: Kirigami.Theme.defaultFont.pointSize * 4
                font.weight: Font.Medium
            }

            RowLayout {
                Layout.alignment: Qt.AlignHCenter
                QQC2.Button {
                    objectName: "reset"
                    text: qsTr("Reset")
                    icon.name: "edit-undo"
                    onClicked: window.model.reset()
                }
                QQC2.Button {
                    objectName: "increment"
                    text: qsTr("Increment")
                    icon.name: "list-add"
                    highlighted: true
                    onClicked: window.model.increment()
                }
            }
        }
    }
}
