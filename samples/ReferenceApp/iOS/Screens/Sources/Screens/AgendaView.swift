import OahuRuntime
import SwiftUI

struct AgendaView: View {
    let model: GalleryViewModel

    var body: some View {
        let rows = model.selection == .studio ? model.studioAgenda : model.homeAgenda
        List {
            Text("\(model.openMinutes) min remaining")
                .font(.headline)
            if model.storage == .saving {
                ProgressView("Saving changes")
            } else if model.storage == .saved {
                Text("Changes saved").foregroundStyle(.secondary)
            }
            if rows.isEmpty {
                Text("No appointments")
            }
            ForEach(rows) { row in
                HStack {
                    Button {
                        model.toggleCompleted(row.key)
                    } label: {
                        Image(systemName: row.completed ? "checkmark.circle.fill" : "circle")
                            .frame(width: 44, height: 44)
                    }
                    .buttonStyle(.borderless)
                    .accessibilityLabel((row.completed ? "Reopen " : "Complete ") + row.title)
                    NavigationLink(value: ProjectRoute.task(row.id, visit: 0)) {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(row.title).strikethrough(row.completed)
                            Text("\(row.start.formatted(date: .abbreviated, time: .shortened)) · \(row.minutes) min")
                                .font(.subheadline).foregroundStyle(.secondary)
                            if row.conflict {
                                Label {
                                    Text("Schedule conflict").foregroundStyle(.primary)
                                } icon: {
                                    Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                                }
                                .font(.subheadline)
                            }
                        }
                    }
                    .accessibilityIdentifier("agenda." + row.key)
                }
            }
        }
        .navigationTitle("Agenda")
    }
}
