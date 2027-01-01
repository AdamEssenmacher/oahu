using AdamE.Oahu;
using FirstTerminal;
using Terminal.Gui.App;

using var app = Application.Create();
app.Init();

// Oahu's loop exists inside Run: mount the view models there, then build the window that shows them.
OahuScreens.Run(app, () =>
{
    var counter = OahuScreens.Mount<ICounterViewModel>(new Counter());
    var tasks = OahuScreens.Mount<ITaskListViewModel>(new TaskList());
    return new MainWindow(counter.Id, tasks.Id);
});
