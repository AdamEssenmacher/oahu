pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import org.kde.kirigami as Kirigami

ApplicationWindow {
    id: window
    required property GalleryViewModel gallery

    visible: true
    title: qsTr("Oahu Planner")
    width: 938
    height: 572
    minimumWidth: 790
    minimumHeight: 530

    property int section: 0
    property string taskId: ""
    property string taskKey: ""
    readonly property bool studio: gallery.selection === "Studio"
    readonly property bool loaded: !["Loading", "ReadFailed", "InvalidPlanner"].includes(gallery.storage)
    readonly property bool saving: gallery.storage === "Saving" || task?.phase === "Saving"
    readonly property bool failed: gallery.storage === "WriteFailed" || gallery.storage === "Conflict"
    readonly property TaskDetailViewModel task: placement.model as TaskDetailViewModel
    readonly property var sections: [qsTr("Agenda"), qsTr("All tasks"), qsTr("Favorites"), qsTr("Inbox")]
    readonly property var icons: ["view-calendar-agenda", "view-list-details", "rating", "mail-folder-inbox"]
    property bool quitAfterSave: false
    property bool forceClose: false

    Component.onCompleted: Qt.callLater(() => gallery.loadPlanner())
    onClosing: close => {
        if (forceClose)
            return
        if (saving) {
            quitAfterSave = true
            close.accepted = false
        } else if (task?.hasChanges || failed) {
            close.accepted = false
            confirmExit.open()
        }
    }
    onSavingChanged: {
        if (quitAfterSave && !saving) {
            quitAfterSave = false
            Qt.callLater(() => window.close())
        }
    }

    OahuMount { id: placement; mountId: window.taskId }
    OahuMount { id: inboxMount; mountId: window.gallery.inboxId }

    function openTask(key: string, id: string): void {
        taskKey = key
        taskId = id
        if (task)
            task.beginEdit()
    }

    RowLayout {
        anchors.fill: parent
        spacing: 0

        ColumnLayout {
            Layout.preferredWidth: 208
            Layout.maximumWidth: 208
            Layout.fillHeight: true
            Layout.margins: 14
            spacing: 6

            RowLayout {
                Layout.leftMargin: 6
                Layout.topMargin: 6
                Layout.bottomMargin: 22
                spacing: 10
                Rectangle {
                    implicitWidth: 34
                    implicitHeight: 34
                    radius: 9
                    color: "#136c68"
                    Kirigami.Icon {
                        anchors.centerIn: parent
                        width: 22
                        height: 22
                        source: "view-calendar"
                        isMask: true
                        color: "white"
                    }
                }
                Label {
                    text: qsTr("Oahu Planner")
                    font.pixelSize: 18
                    font.weight: Font.DemiBold
                }
            }

            Label {
                Layout.leftMargin: 6
                text: qsTr("Workspace")
                opacity: 0.72
            }
            ComboBox {
                objectName: "workspace"
                Accessible.name: qsTr("Workspace")
                Layout.fillWidth: true
                model: ["Studio", "Home"]
                currentIndex: window.studio ? 0 : 1
                enabled: window.loaded && !window.task
                onActivated: window.gallery.editSelection(currentText)
            }
            Label {
                Layout.topMargin: 24
                Layout.leftMargin: 6
                Layout.bottomMargin: 4
                text: window.gallery.project
                font.weight: Font.DemiBold
            }
            Repeater {
                model: window.sections
                delegate: ItemDelegate {
                    required property int index
                    required property string modelData
                    objectName: "nav-" + index
                    Layout.fillWidth: true
                    implicitHeight: 40
                    text: modelData
                    icon.name: window.icons[index]
                    highlighted: window.section === index
                    enabled: window.loaded && !window.task
                    onClicked: window.section = index
                }
            }
            Item { Layout.fillHeight: true }
            Button {
                objectName: "undo"
                Layout.fillWidth: true
                visible: window.gallery.canUndoDelete && !window.task
                text: qsTr("Undo deletion")
                icon.name: "edit-undo"
                onClicked: window.gallery.undoDelete()
            }
            Kirigami.Separator { Layout.fillWidth: true }
            RowLayout {
                Layout.margins: 6
                Kirigami.Icon {
                    implicitWidth: 16
                    implicitHeight: 16
                    source: window.failed ? "dialog-warning" : window.gallery.storage === "Saved" ? "dialog-ok" : "drive-harddisk"
                }
                Label {
                    objectName: "storage"
                    text: {
                        switch (window.gallery.storage) {
                        case "Loading": return qsTr("Loading…")
                        case "Ready": return qsTr("Stored locally")
                        case "Saving": return qsTr("Saving…")
                        case "Saved": return qsTr("Changes saved")
                        case "Conflict": return qsTr("File changed")
                        case "WriteFailed": return qsTr("Save failed")
                        default: return qsTr("Could not load")
                        }
                    }
                }
            }
        }
        Kirigami.Separator { Layout.fillHeight: true }

        Rectangle {
            Layout.fillWidth: true
            Layout.fillHeight: true
            color: window.palette.base
            ColumnLayout {
                anchors.fill: parent
                anchors.margins: 28
                spacing: 12
                enabled: !window.quitAfterSave
                Kirigami.InlineMessage {
                    Layout.fillWidth: true
                    visible: window.failed
                    type: Kirigami.MessageType.Error
                    text: window.gallery.storage === "Conflict"
                        ? qsTr("Another window changed the planner. Restart to load its version. Your changes are unsaved.")
                        : qsTr("Could not save to this device.")
                    actions: [
                        Kirigami.Action {
                            text: qsTr("Retry")
                            visible: window.gallery.storage === "WriteFailed"
                            onTriggered: window.gallery.retryWrite()
                        }
                    ]
                }
                StackLayout {
                    Layout.fillHeight: true
                    Layout.fillWidth: true
                    currentIndex: !window.loaded ? 0 : window.task ? 3 : window.section === 3 ? 2 : 1
                    Item {
                        ColumnLayout {
                            anchors.centerIn: parent
                            BusyIndicator { running: window.gallery.storage === "Loading"; visible: running; Layout.alignment: Qt.AlignHCenter }
                            Label {
                                text: window.gallery.storage === "Loading" ? qsTr("Opening planner…") : qsTr("Could not open the planner.")
                            }
                            Button {
                                visible: window.gallery.storage !== "Loading"
                                Layout.alignment: Qt.AlignHCenter
                                text: qsTr("Try again")
                                onClicked: window.gallery.loadPlanner()
                            }
                            Button {
                                objectName: "recover"
                                Layout.alignment: Qt.AlignHCenter
                                visible: window.gallery.storage === "InvalidPlanner"
                                text: qsTr("Recover planner…")
                                onClicked: confirmRecovery.open()
                            }
                        }
                    }
                    Board {
                        gallery: window.gallery
                        section: window.section
                        heading: window.sections[window.section]
                        onVisit: (key, id) => window.openTask(key, id)
                        onAdd: addDialog.open()
                    }
                    Inbox { inbox: inboxMount.model as InboxViewModel }
                    Loader {
                        active: !!window.task
                        sourceComponent: TaskPage {
                            task: window.task
                            origin: window.sections[window.section]
                            onBack: window.taskId = ""
                            onRemove: {
                                window.taskId = ""
                                window.gallery.deleteTasks([window.taskKey])
                            }
                        }
                    }
                }
            }
        }
    }

    Dialog {
        id: addDialog
        anchors.centerIn: parent
        title: qsTr("New task")
        modal: true
        width: 360
        standardButtons: Dialog.Ok | Dialog.Cancel
        onOpened: {
            newTitle.clear()
            standardButton(Dialog.Ok).enabled = false
            newTitle.forceActiveFocus()
        }
        onAccepted: window.gallery.addTask(newTitle.text)
        TextField {
            id: newTitle
            objectName: "newTitle"
            width: parent.width
            placeholderText: qsTr("Task title")
            onAccepted: if (text.trim()) addDialog.accept()
            onTextChanged: addDialog.standardButton(Dialog.Ok).enabled = text.trim().length > 0
        }
    }

    Dialog {
        id: confirmRecovery
        implicitWidth: Kirigami.Units.gridUnit * 20
        title: qsTr("Recover planner?")
        modal: true
        anchors.centerIn: parent
        standardButtons: Dialog.Ok | Dialog.Cancel
        onOpened: standardButton(Dialog.Ok).objectName = "confirmRecovery"
        contentItem: Label {
            text: qsTr("Back up the unreadable file and start again with the example tasks?")
            wrapMode: Text.Wrap
        }
        onAccepted: window.gallery.recoverPlanner()
    }

    Dialog {
        id: confirmExit
        implicitWidth: Kirigami.Units.gridUnit * 20
        title: qsTr("Quit without saving?")
        anchors.centerIn: parent
        modal: true
        standardButtons: Dialog.Discard | Dialog.Cancel
        contentItem: Label { text: qsTr("Your unsaved changes will be lost."); wrapMode: Text.Wrap }
        onDiscarded: {
            window.forceClose = true
            window.close()
        }
    }
}
