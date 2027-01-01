pragma ComponentBehavior: Bound
import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import org.kde.kirigami as Kirigami

ColumnLayout {
    id: board
    required property GalleryViewModel gallery
    required property int section
    required property string heading
    readonly property bool agenda: section === 0
    readonly property bool studio: gallery.selection === "Studio"
    readonly property bool reorder: section === 1 && !filterField.text
    signal visit(string key, string id)
    signal add()
    spacing: 16

    onSectionChanged: filterField.clear()
    onStudioChanged: filterField.clear()

    Tasks {
        id: tasks
        sourceModel: board.studio ? board.gallery.studioTasks : board.gallery.homeTasks
        favoritesOnly: board.section === 2
        search: filterField.text
    }

    RowLayout {
        Layout.fillWidth: true
        Label {
            Layout.fillWidth: true
            text: board.heading
            font.pixelSize: 27
            font.weight: Font.DemiBold
        }
        Button {
            objectName: "newTask"
            visible: board.section !== 2
            text: qsTr("New task")
            icon.name: "list-add"
            highlighted: true
            onClicked: board.add()
        }
    }
    Rectangle {
        Layout.fillWidth: true
        implicitHeight: 68
        visible: board.agenda
        color: Qt.rgba(accent.r, accent.g, accent.b, 0.10)
        readonly property color accent: Kirigami.Theme.highlightColor
        radius: 8
        RowLayout {
            anchors.fill: parent
            anchors.margins: 16
            spacing: 12
            Kirigami.Icon {
                source: "chronometer"
                implicitWidth: 24
                implicitHeight: 24
                isMask: true
                color: Kirigami.Theme.textColor
            }
            Label {
                objectName: "remaining"
                Layout.fillWidth: true
                text: qsTr("%1 min remaining").arg(board.gallery.openMinutes)
                font.pixelSize: 18
                font.weight: Font.Medium
            }
            Label {
                text: rows.count === 1 ? qsTr("1 appointment") : qsTr("%1 appointments").arg(rows.count)
                opacity: 0.75
            }
        }
    }
    TextField {
        id: filterField
        objectName: "search"
        visible: !board.agenda
        Layout.fillWidth: true
        placeholderText: qsTr("Search by title")
    }

    ListView {
        id: rows
        objectName: "rows"
        Layout.fillHeight: true
        Layout.fillWidth: true
        clip: true
        currentIndex: -1
        model: board.agenda ? (board.studio ? board.gallery.studioAgenda : board.gallery.homeAgenda) : tasks
        ScrollBar.vertical: ScrollBar {}
        delegate: ItemDelegate {
            id: row
            required property string key
            required property var item
            required property int index
            readonly property bool appointment: item.minutes !== undefined
            objectName: "row-" + key
            width: rows.width - 14
            height: 84
            leftPadding: 4
            rightPadding: 8
            Accessible.name: item.title
            onClicked: board.visit(key, tasks.mountId(key))
            contentItem: RowLayout {
                spacing: 10
                CheckBox {
                    objectName: "toggle-" + row.key
                    Accessible.name: row.item.completed ? qsTr("Reopen %1").arg(row.item.title)
                                                      : qsTr("Complete %1").arg(row.item.title)
                    checked: row.item.completed
                    onToggled: board.gallery.toggleCompleted(row.key)
                }
                ColumnLayout {
                    Layout.fillWidth: true
                    spacing: 5
                    Label {
                        Layout.fillWidth: true
                        objectName: "title-" + row.key
                        elide: Text.ElideRight
                        textFormat: Text.PlainText
                        text: row.item.title
                        font.pixelSize: 16
                        font.weight: Font.Medium
                        font.strikeout: row.item.completed
                        opacity: row.item.completed ? 0.62 : 1
                    }
                    Label {
                        visible: row.appointment
                        text: row.appointment ? qsTr("%1 · %2 min").arg(
                            Qt.formatDateTime(new Date(Number(row.item.start)), "ddd, MMM d · hh:mm")).arg(row.item.minutes) : ""
                        opacity: 0.72
                    }
                }
                RowLayout {
                    objectName: "warning-" + row.key
                    visible: row.appointment && row.item.conflict
                    spacing: 6
                    Kirigami.Icon {
                        implicitWidth: 16
                        implicitHeight: 16
                        source: "dialog-warning"
                    }
                    Label { text: qsTr("Schedule conflict"); color: Kirigami.Theme.negativeTextColor }
                }
                Label {
                    visible: row.appointment && row.item.completed
                    text: qsTr("Completed")
                    color: Kirigami.Theme.positiveTextColor
                }
                ToolButton {
                    visible: !row.appointment
                    objectName: "star-" + row.key
                    icon.name: row.item.isFavorite ? "rating" : "non-starred-symbolic"
                    text: row.item.isFavorite ? qsTr("Remove from favorites") : qsTr("Add to favorites")
                    display: AbstractButton.IconOnly
                    ToolTip.visible: hovered
                    ToolTip.text: text
                    onClicked: board.gallery.toggleTaskFavorite(row.key)
                }
                ToolButton {
                    visible: !row.appointment && board.reorder
                    enabled: row.index > 0
                    icon.name: "go-up"
                    text: qsTr("Move up")
                    display: AbstractButton.IconOnly
                    onClicked: board.gallery.moveTask({ key: row.key, to: row.index - 1 })
                }
                ToolButton {
                    visible: !row.appointment && board.reorder
                    enabled: row.index + 1 < rows.count
                    icon.name: "go-down"
                    text: qsTr("Move down")
                    display: AbstractButton.IconOnly
                    onClicked: board.gallery.moveTask({ key: row.key, to: row.index + 1 })
                }
                Kirigami.Icon {
                    implicitWidth: 18
                    implicitHeight: 18
                    opacity: 0.6
                    source: "go-next"
                }
            }
            Kirigami.Separator { anchors.bottom: parent.bottom; width: parent.width }
        }
        Label {
            anchors.centerIn: parent
            visible: !rows.count
            text: filterField.text ? qsTr("No matching tasks") : board.section === 2 ? qsTr("No favorite tasks") : qsTr("No tasks yet")
        }
    }
}
