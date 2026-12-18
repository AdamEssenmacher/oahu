using AdamE.Oahu;
using AdamE.Oahu.Testing;
using Xunit;

namespace ReferenceApp;

public sealed class PlannerTests
{
    internal sealed class Children(OahuTestLoop loop) : IChildScreens
    {
        public List<ITaskDetailViewModel> Tasks { get; } = [];

        public OahuMount Mount<T>(T model) where T : class
        {
            if (model is ITaskDetailViewModel task) Tasks.Add(task);
            return loop.Mount(model);
        }
    }

    [Fact]
    public void Long_appointment_overlaps_both_shorter_ones_but_touching_endpoints_are_free()
    {
        var first = PlannedTask.Create("studio-a", "First");
        var nested = first with { Key = "studio-b", Start = first.Start.AddMinutes(5), Minutes = 15 };
        var later = nested with { Key = "studio-c", Start = nested.End };
        var next = first with { Key = "studio-d", Start = first.End };
        var agenda = Agenda.Build([next, later, first, nested]);
        Assert.Equal([first, nested, later, next], agenda.Items.Select(a => a.Task));
        Assert.Equal([true, true, true, false], agenda.Items.Select(a => a.Conflict));
        Assert.Equal(150, agenda.OpenMinutes);
    }

    [Fact]
    public void Completing_and_reopening_recompute_conflicts_only_in_the_active_workspace()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var gallery = new Gallery(new Children(loop), null);
            await gallery.LoadPlanner(default);
            gallery.Selection.Edit(Workspace.Home);
            gallery.ToggleCompleted("home-soil");
            Assert.Equal(60, gallery.OpenMinutes.Current);
            Assert.True(gallery.HomeTasks.Items.Single(t => t.Key == "home-soil").Completed);
            Assert.All(gallery.HomeAgenda.Items, row => Assert.False(row.Conflict));
            Assert.True(gallery.HomeAgenda.Items.Last().Completed);
            gallery.ToggleCompleted("home-soil");
            Assert.All(gallery.HomeAgenda.Items, row => Assert.True(row.Conflict));
            gallery.Selection.Edit(Workspace.Studio);
            Assert.Equal(180, gallery.OpenMinutes.Current);
        });
    }

    [Fact]
    public void Undo_restores_domain_identity_and_order_but_replaces_the_mount()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var gallery = new Gallery(new Children(loop), null);
            await gallery.LoadPlanner(default);
            gallery.AddTask("  Walk  ");
            var row = gallery.StudioTasks.Items.Last();
            Assert.Equal("Walk", row.Title);
            gallery.MoveTask(new(row.Key, 0));
            gallery.ToggleTaskFavorite(row.Key);
            gallery.DeleteTasks(OahuList.Create(row.Key));
            Assert.DoesNotContain(gallery.StudioAgenda.Items, item => item.Key == row.Key);
            gallery.UndoDelete();
            var restored = gallery.StudioTasks.Items.First();
            Assert.Equal(row.Key, restored.Key);
            Assert.NotEqual(row.MountId, restored.MountId);
            Assert.True(restored.IsFavorite);
            Assert.Contains(gallery.StudioAgenda.Items, item => item.Key == row.Key);
        });
    }

    [Fact]
    public void Failed_edit_preserves_the_draft_until_retry_commits_both_values()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            int changes = 0;
            var task = new ProjectTask(PlannedTask.Create("home-a", "Old"), () => changes++);
            task.BeginEdit();
            task.DraftTitle.Edit("New");
            task.DraftMinutes.Edit(90);
            await task.Save(true, default);
            Assert.Equal(EditPhase.Failed, task.Phase.Current);
            Assert.Equal("Old", task.Saved.Title);
            Assert.Equal(60, task.Saved.Minutes);
            Assert.Equal("New", task.DraftTitle.Current);
            Assert.Equal(0, changes);
            await task.Save(false, default);
            Assert.Equal("New", task.Saved.Title);
            Assert.Equal(90, task.Saved.Minutes);
            Assert.Equal(1, changes);
        });
    }

    [Fact]
    public void Duration_is_elapsed_time_across_the_New_York_clock_change()
    {
        var task = PlannedTask.Create("home-a", "Walk");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var appointment = task.Reschedule(task.Start, 75);
        Assert.Equal(new TimeSpan(1, 30, 0), TimeZoneInfo.ConvertTime(appointment.Start, zone).TimeOfDay);
        Assert.Equal(new TimeSpan(3, 45, 0), TimeZoneInfo.ConvertTime(appointment.End, zone).TimeOfDay);
    }

    [Fact]
    public void Detail_edits_reach_favorites_and_agenda_without_replacing_the_screen()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var children = new Children(loop);
            var gallery = new Gallery(children, null);
            await gallery.LoadPlanner(default);
            gallery.AddTask("Walk");
            var row = gallery.StudioTasks.Items.Last();
            var task = children.Tasks.Single(t => t.Title.Current == "Walk");
            task.ToggleFavorite();
            task.Duration.Edit(TimeSpan.FromMinutes(75));
            Assert.Equal(255, gallery.OpenMinutes.Current);
            task.BeginEdit();
            task.DraftTitle.Edit("Evening walk");
            await task.Save(false, default);
            task.ToggleCompleted();
            var updated = gallery.StudioTasks.Items.Last();
            Assert.Equal(row.MountId, updated.MountId);
            Assert.True(updated.IsFavorite);
            Assert.True(updated.Completed);
            Assert.Equal("Evening walk", updated.Title);
            var appointment = gallery.StudioAgenda.Items.Single(a => a.Key == row.Key);
            Assert.Equal(updated.Title, appointment.Title);
            Assert.Equal(75, appointment.Minutes);
            Assert.True(appointment.Completed);
            Assert.Equal(180, gallery.OpenMinutes.Current);
        });
    }

    [Fact]
    public void Older_inbox_reply_cannot_replace_a_newer_suggestion()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var inbox = new Inbox(_ => { });
            var first = inbox.Refresh(ReplyMode.Held, default);
            await inbox.Refresh(ReplyMode.Normal, default);
            inbox.ReleaseReply();
            await first;
            Assert.Equal("Review delivery 2", inbox.Suggestion.Current);
        });
    }
}
