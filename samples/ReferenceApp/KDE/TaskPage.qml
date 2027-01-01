pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import org.kde.kirigami as Kirigami

ColumnLayout {
    id: page
    required property TaskDetailViewModel task
    required property string origin
    readonly property bool busy: task?.phase === "Saving"
    signal back()
    signal remove()
    spacing: 16

    function leave(): void {
        if (task.hasChanges)
            discardDialog.open()
        else {
            task.discard()
            back()
        }
    }

    RowLayout {
        Button {
            objectName: "back"
            icon.name: "go-previous"
            text: qsTr("Back to %1").arg(page.origin)
            flat: true
            enabled: !page.busy
            onClicked: page.leave()
        }
        Item { Layout.fillWidth: true }
        ToolButton {
            objectName: "favorite"
            text: page.task?.isFavorite ? qsTr("Remove from favorites") : qsTr("Add to favorites")
            icon.name: page.task?.isFavorite ? "rating" : "non-starred-symbolic"
            enabled: !page.busy
            onClicked: page.task.toggleFavorite()
        }
    }
    Label {
        objectName: "detailTitle"
        Layout.fillWidth: true
        elide: Text.ElideRight
        textFormat: Text.PlainText
        text: page.task?.title ?? ""
        font.pixelSize: 25
        font.weight: Font.DemiBold
    }
    RowLayout {
        Button {
            objectName: "completeTask"
            text: page.task?.completed ? qsTr("Reopen task") : qsTr("Complete task")
            icon.name: page.task?.completed ? "edit-undo" : "dialog-ok"
            enabled: !page.busy
            onClicked: page.task.toggleCompleted()
        }
        Item { Layout.fillWidth: true }
        Button {
            objectName: "deleteTask"
            text: qsTr("Delete task…")
            icon.name: "edit-delete"
            enabled: !page.busy
            flat: true
            onClicked: confirmDelete.open()
        }
    }
    Kirigami.Separator { Layout.fillWidth: true }
    GridLayout {
        Layout.fillWidth: true
        columns: 2
        rowSpacing: 14
        columnSpacing: 20
        enabled: !page.busy
        Label { text: qsTr("Title") }
        TextField {
            id: draft
            objectName: "draft"
            Layout.fillWidth: true
            Accessible.name: qsTr("Task title")
            OahuTextBinding {
                field: draft
                value: page.task?.draftTitle ?? ""
                onProposed: (text) => page.task.editDraftTitle(text)
            }
        }
        Label { text: qsTr("Minutes") }
        SpinBox {
            objectName: "minutes"
            Accessible.name: qsTr("Minutes")
            from: 15
            to: 480
            stepSize: 15
            editable: true
            value: page.task?.draftMinutes ?? 15
            onValueModified: page.task.editDraftMinutes(value)
        }
        Label { text: qsTr("Start") }
        RowLayout {
            Label {
                Layout.fillWidth: true
                text: page.task ? Qt.formatDateTime(new Date(Number(page.task.start)), "ddd, MMM d yyyy · hh:mm") : ""
            }
            Repeater {
                model: [-15, 15]
                delegate: Button {
                    required property int modelData
                    text: modelData < 0 ? qsTr("−15 min") : qsTr("+15 min")
                    onClicked: page.task.editStart(String(Number(page.task.start) + modelData * 60000))
                }
            }
        }
    }

    RowLayout {
        Layout.fillWidth: true
        Label {
            Layout.fillWidth: true
            text: page.busy ? qsTr("Saving task…") : page.task?.phase === "Failed" ? qsTr("Save failed. Your draft is still here.")
                : page.task?.hasChanges ? qsTr("Unsaved draft") : qsTr("Start time and completion save immediately.")
            wrapMode: Text.Wrap
            opacity: 0.75
        }
        Button {
            objectName: "saveTask"
            highlighted: true
            text: page.task?.phase === "Failed" ? qsTr("Retry") : qsTr("Save changes")
            enabled: page.task?.canSave ?? false
            onClicked: page.task.save(false)
        }
    }
    Connections {
        target: page.task
        function onPhaseChanged(): void {
            if (page.task.phase === "Saved")
                Qt.callLater(() => page.back())
        }
    }
    Item {
        Layout.fillHeight: true
        Dialog {
            id: discardDialog
            parent: Overlay.overlay
            anchors.centerIn: parent
            title: qsTr("Discard the draft?")
            modal: true
            standardButtons: Dialog.Discard | Dialog.Cancel
            onDiscarded: {
                page.task.discard()
                page.back()
            }
        }
        Dialog {
            id: confirmDelete
            parent: Overlay.overlay
            anchors.centerIn: parent
            title: qsTr("Delete this task?")
            modal: true
            standardButtons: Dialog.Yes | Dialog.No
            onOpened: standardButton(Dialog.Yes).objectName = "confirmDelete"
            onAccepted: page.remove()
        }
    }
}
