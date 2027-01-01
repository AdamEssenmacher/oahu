pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

ColumnLayout {
    id: page
    required property EditorViewModel editor
    spacing: 12

    RowLayout {
        Label {
            text: qsTr("Edit plan")
            font.pixelSize: 23
            font.weight: Font.DemiBold
            Layout.fillWidth: true
        }
        Button {
            objectName: "back"
            text: qsTr("Done")
            onClicked: page.editor.dismiss()
        }
    }

    Label { text: qsTr("Title") }
    TextField {
        id: titleField
        objectName: "title"
        Layout.fillWidth: true
        Accessible.name: qsTr("Title")
        OahuTextBinding {
            field: titleField
            value: page.editor ? page.editor.title : ""
            onProposed: (text) => page.editor.editTitle(text)
        }
    }

    RowLayout {
        Label {
            text: qsTr("Rows")
            Layout.fillWidth: true
        }
        Button {
            text: qsTr("Move first row down")
            onClicked: page.editor.moveFirst()
        }
    }

    ListView {
        id: lines
        objectName: "lines"
        Layout.fillWidth: true
        Layout.fillHeight: true
        clip: true
        model: page.editor ? page.editor.lines : null
        cacheBuffer: 0
        reuseItems: true
        currentIndex: -1
        ScrollBar.vertical: ScrollBar {}

        delegate: Item {
            id: row
            required property string key
            required property var item
            required property int index
            property int reuses: 0
            ListView.onReused: ++reuses
            width: lines.width
            height: 44
            TextField {
                id: input
                objectName: row.key
                anchors.verticalCenter: parent.verticalCenter
                width: parent.width - 24
                Accessible.name: qsTr("Row %1").arg(row.index + 1)
                OahuTextBinding {
                    field: input
                    identity: row.key
                    value: row.item.text
                    onProposed: (text) => page.editor.revise({ key: row.key, text: text })
                }
            }
        }
    }

    Label {
        text: qsTr("Edits become uppercase. An exclamation mark is refused.")
        wrapMode: Text.Wrap
        Layout.fillWidth: true
    }
}
