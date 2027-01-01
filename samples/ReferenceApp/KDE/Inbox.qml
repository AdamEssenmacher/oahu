import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import org.kde.kirigami as Kirigami

ColumnLayout {
    id: page
    required property InboxViewModel inbox
    readonly property bool busy: inbox?.busy ?? false
    spacing: 16

    Label { text: qsTr("Inbox"); font.pixelSize: 27; font.weight: Font.DemiBold }
    Label { text: qsTr("Get a suggested task for this workspace.") }
    RowLayout {
        Button {
            objectName: "refresh"
            text: page.busy ? qsTr("Cancel") : qsTr("Refresh")
            icon.name: page.busy ? "process-stop" : "view-refresh"
            onClicked: page.busy ? page.inbox.cancel() : page.inbox.refresh("Normal")
        }
        BusyIndicator { running: page.busy; visible: running }
    }
    Kirigami.Separator { Layout.fillWidth: true }
    Label { text: page.inbox?.problem ?? ""; visible: text.length > 0; color: Kirigami.Theme.negativeTextColor }
    Label { text: page.inbox?.suggestion ?? ""; visible: text.length > 0; font.pixelSize: 18 }
    Button {
        objectName: "acceptSuggestion"
        visible: !!page.inbox?.suggestion
        enabled: !page.busy
        text: qsTr("Add to project")
        icon.name: "list-add"
        onClicked: page.inbox.accept()
    }
    Item { Layout.fillHeight: true }
}
