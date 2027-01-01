pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls

ApplicationWindow {
    id: window
    required property WorkspaceViewModel workspace

    visible: true
    title: qsTr("Oahu · Editing")
    width: 432
    height: 468
    minimumWidth: 360
    minimumHeight: 350

    OahuMount {
        id: placement
        objectName: "placement"
        mountId: window.workspace.editorId
    }

    Button {
        objectName: "open"
        anchors.centerIn: parent
        text: qsTr("Open editor")
        visible: !page.active
        onClicked: window.workspace.showEditor()
    }

    Loader {
        id: page
        anchors.fill: parent
        anchors.margins: 24
        active: placement.model !== null
        sourceComponent: Editor {
            editor: placement.model as EditorViewModel
        }
    }
}
