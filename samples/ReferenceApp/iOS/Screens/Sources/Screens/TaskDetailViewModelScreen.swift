import SwiftUI

struct TaskDetailViewModelScreen: View {
    let model: TaskDetailViewModel

    var body: some View {
        List {
            Section("Task details") {
                Text(model.title).font(.title2.bold())
                Button {
                    model.toggleFavorite()
                } label: {
                    Label(model.isFavorite ? "Remove from Favorites" : "Add to Favorites",
                          systemImage: model.isFavorite ? "star.slash" : "star")
                }
            }
            TaskEditorButton(model: model)
            NavigationLink("Schedule") {
                TaskSchedule(model: model)
            }
        }
        .navigationTitle("Task")
    }
}
