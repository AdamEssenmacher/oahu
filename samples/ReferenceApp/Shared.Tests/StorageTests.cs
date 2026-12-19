using System.Text.Json;
using AdamE.Oahu.Testing;
using Xunit;

namespace ReferenceApp;

public sealed class StorageTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private string FileName => Path.Combine(_directory.FullName, "planner.json");
    public void Dispose() => _directory.Delete(true);

    [Fact]
    public async Task Saved_order_schedule_and_flags_survive_a_new_store()
    {
        var store = new PlannerStore(FileName);
        var seed = await store.LoadAsync();
        var task = seed.Home[0] with { Title = "Walk", Favorite = true, Completed = true,
            Minutes = 90, DueDay = new DateOnly(2027, 1, 1), Reminder = new TimeOnly(8, 45) };
        await store.SaveAsync(seed with { Home = [seed.Home[1], task], Studio = [] });
        var loaded = await new PlannerStore(FileName).LoadAsync();
        Assert.Empty(loaded.Studio);
        Assert.Equal([seed.Home[1], task], loaded.Home);
    }

    [Fact]
    public async Task Later_snapshot_wins_and_invalid_keys_cannot_replace_it()
    {
        var store = new PlannerStore(FileName);
        var seed = PlannerDocument.Example();
        await Task.WhenAll(store.SaveAsync(seed), store.SaveAsync(seed with { Home = [] }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.SaveAsync(seed with { Home = [seed.Home[0], seed.Home[0]] }));
        Assert.Empty((await store.LoadAsync()).Home);
    }

    [Fact]
    public async Task Broken_data_is_never_silently_replaced_with_examples()
    {
        File.WriteAllText(FileName, "{broken");
        await Assert.ThrowsAsync<JsonException>(() => new PlannerStore(FileName).LoadAsync());
        Assert.Equal("{broken", File.ReadAllText(FileName));
    }

    [Fact]
    public async Task Recovery_fixture_never_seeds_or_replaces_the_regular_planner()
    {
        var directory = _directory.FullName;
        var id = Guid.NewGuid().ToString("N");
        var regular = new PlannerStore(FileName);
        await regular.SaveAsync(PlannerDocument.Example() with { Studio = [] });
        var original = File.ReadAllBytes(FileName);
        var fixture = PlannerStore.PathForLaunch(directory, "invalid-" + id);
        Assert.Equal(Path.Combine(directory, $"test-invalid-{id}.json"), fixture);
        Assert.NotEqual(PlannerStore.PathForLaunch(directory, id), fixture);
        Assert.Equal(FileName, PlannerStore.PathForLaunch(directory, "invalid-../planner"));
        Assert.Null(PlannerStore.PathForLaunch(directory, "memory"));

        await Assert.ThrowsAsync<JsonException>(() => new PlannerStore(fixture!).LoadAsync());
        Assert.Equal("{", File.ReadAllText(fixture!));
        Assert.Equal(original, File.ReadAllBytes(FileName));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"Version\":2,\"Studio\":[],\"Home\":[]}")]
    [InlineData("{\"Version\":1,\"Studio\":[null],\"Home\":[]}")]
    public void Confirmed_recovery_keeps_the_original_and_starts_a_writable_planner(string invalid)
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            File.WriteAllText(FileName, invalid);
            var original = File.ReadAllBytes(FileName);
            var gallery = new Gallery(new PlannerTests.Children(loop), FileName);
            await gallery.RecoverPlanner(default); // No failed load yet.
            await gallery.LoadPlanner(default);
            await gallery.LoadPlanner(default);
            Assert.Equal(StoragePhase.InvalidPlanner, gallery.Storage.Current);
            Assert.Empty(gallery.StudioTasks.Items);
            Assert.Equal(original, File.ReadAllBytes(FileName));
            Assert.Empty(_directory.GetFiles("*.bak"));

            await Task.WhenAll(gallery.RecoverPlanner(default), gallery.RecoverPlanner(default),
                gallery.LoadPlanner(default));
            Assert.Equal(StoragePhase.Ready, gallery.Storage.Current);
            Assert.Equal(180, gallery.OpenMinutes.Current);
            Assert.Equal(2, gallery.HomeTasks.Items.Count);
            Assert.Equal(3, (await new PlannerStore(FileName).LoadAsync()).Studio.Length);
            gallery.ToggleCompleted("studio-proof");
            var next = new Gallery(new PlannerTests.Children(loop), FileName);
            await next.LoadPlanner(default);
            Assert.Equal(120, next.OpenMinutes.Current);
            await next.RecoverPlanner(default); // A late confirmation cannot reset an open board.
            Assert.Equal(120, next.OpenMinutes.Current);
            Assert.Equal(original, File.ReadAllBytes(Assert.Single(_directory.GetFiles("*.bak")).FullName));
        });
    }

    [Fact]
    public void Stale_confirmation_loads_the_other_windows_repaired_planner()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            File.WriteAllText(FileName, "broken");
            var first = new Gallery(new PlannerTests.Children(loop), FileName);
            var second = new Gallery(new PlannerTests.Children(loop), FileName);
            await first.LoadPlanner(default);
            await second.LoadPlanner(default);
            await first.RecoverPlanner(default);
            first.ToggleCompleted("studio-proof");
            await second.RecoverPlanner(default);
            Assert.Equal(StoragePhase.Ready, second.Storage.Current);
            Assert.Equal(120, second.OpenMinutes.Current);
            Assert.Single(_directory.GetFiles("*.bak"));
        });
    }

    [Fact]
    public void Different_invalid_bytes_need_new_consent_and_never_replace_a_backup()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var gallery = new Gallery(new PlannerTests.Children(loop), FileName);
            File.WriteAllText(FileName, "first");
            await gallery.LoadPlanner(default);
            File.WriteAllText(FileName, "second");
            await gallery.RecoverPlanner(default);
            Assert.Equal(StoragePhase.InvalidPlanner, gallery.Storage.Current);
            Assert.Equal("second", File.ReadAllText(FileName));
            Assert.Empty(_directory.GetFiles("*.bak"));
            await gallery.RecoverPlanner(default);

            File.WriteAllText(FileName, "third");
            var next = new Gallery(new PlannerTests.Children(loop), FileName);
            await next.LoadPlanner(default);
            await next.RecoverPlanner(default);
            Assert.Equal(["second", "third"], _directory.GetFiles("*.bak")
                .Select(file => File.ReadAllText(file.FullName)).Order());
        });
    }

    [Fact]
    public void Access_and_replacement_failures_leave_the_original_in_place()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var gallery = new Gallery(new PlannerTests.Children(loop), FileName);
            Directory.CreateDirectory(FileName);
            await gallery.LoadPlanner(default);
            await gallery.RecoverPlanner(default);
            Assert.Equal(StoragePhase.ReadFailed, gallery.Storage.Current);
            Directory.Delete(FileName);

            File.WriteAllText(FileName, "broken");
            await gallery.LoadPlanner(default);
            Directory.CreateDirectory(FileName + ".tmp");
            await gallery.RecoverPlanner(default);
            Assert.Equal(StoragePhase.ReadFailed, gallery.Storage.Current);
            Assert.Empty(gallery.StudioTasks.Items);
            Assert.Equal("broken", File.ReadAllText(FileName));
            Assert.Empty(_directory.GetFiles("*.bak"));
            Directory.Delete(FileName + ".tmp");
            await gallery.LoadPlanner(default);
            await gallery.RecoverPlanner(default);
            Assert.Equal(StoragePhase.Ready, gallery.Storage.Current);
        });
    }

    [Fact]
    public void New_task_link_and_committed_values_survive_reconstruction_with_fresh_mounts()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var children = new PlannerTests.Children(loop);
            var gallery = new Gallery(children, FileName);
            await gallery.LoadPlanner(default);
            gallery.AddTask("Walk");
            var original = gallery.StudioTasks.Items.Last();
            var task = children.Tasks.Single(t => t.Title.Current == "Walk");
            task.ToggleFavorite();
            task.BeginEdit();
            task.DraftTitle.Edit("Night walk");
            task.DraftMinutes.Edit(90);
            await task.Save(false, default);
            task.DueDay.Edit(new DateOnly(2026, 3, 9));
            task.Reminder.Edit(new TimeOnly(9, 15));
            task.BeginEdit();
            task.DraftTitle.Edit("Unsaved");

            var newChildren = new PlannerTests.Children(loop);
            var next = new Gallery(newChildren, FileName);
            Assert.True(next.OpenLink("oahu-reference://task/" + original.Key));
            await next.LoadPlanner(default);
            var link = Assert.IsType<TaskLink>(next.PendingLink.Current);
            var row = next.StudioTasks.Items.Single(t => t.Key == link.Key);
            Assert.NotEqual(original.MountId, row.MountId);
            Assert.True(row.IsFavorite);
            Assert.Equal("Night walk", row.Title);
            var restored = newChildren.Tasks.Single(t => t.Title.Current == row.Title);
            Assert.Equal(TimeSpan.FromMinutes(90), restored.Duration.Current);
            Assert.Equal(new DateOnly(2026, 3, 9), restored.DueDay.Current);
            Assert.Equal(new TimeOnly(9, 15), restored.Reminder.Current);
            Assert.Equal(EditPhase.Idle, restored.Phase.Current);
            Assert.Equal(270, next.OpenMinutes.Current);
        });
    }

    [Fact]
    public void Retry_load_recovers_the_original_board_after_a_read_failure()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            File.WriteAllText(FileName, "{broken");
            var store = new PlannerStore(FileName);
            var gallery = new Gallery(new PlannerTests.Children(loop), FileName);
            await gallery.LoadPlanner(default);
            Assert.Equal(StoragePhase.InvalidPlanner, gallery.Storage.Current);
            Assert.Empty(gallery.StudioTasks.Items);
            File.Delete(FileName);
            await store.SaveAsync(PlannerDocument.Example() with { Studio = [] });
            await gallery.LoadPlanner(default);
            Assert.Equal(StoragePhase.Ready, gallery.Storage.Current);
            Assert.Empty(gallery.StudioTasks.Items);
            Assert.Equal(2, gallery.HomeTasks.Items.Count);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stale_gallery_cannot_replace_another_activitys_commit(bool existingFile)
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            if (existingFile) await new PlannerStore(FileName).SaveAsync(PlannerDocument.Example());
            var first = new Gallery(new PlannerTests.Children(loop), FileName);
            var second = new Gallery(new PlannerTests.Children(loop), FileName);
            await first.LoadPlanner(default);
            await second.LoadPlanner(default);
            Assert.Equal(StoragePhase.Ready, second.Storage.Current);

            second.ToggleCompleted("studio-proof");
            while (second.Storage.Current == StoragePhase.Saving) await Task.Yield();
            Assert.Equal(StoragePhase.Saved, second.Storage.Current);
            first.ToggleTaskFavorite("studio-references");
            while (first.Storage.Current == StoragePhase.Saving) await Task.Yield();
            Assert.Equal(StoragePhase.Conflict, first.Storage.Current);
            await first.RetryWrite();
            Assert.Equal(StoragePhase.Conflict, first.Storage.Current);

            var saved = await new PlannerStore(FileName).LoadAsync();
            Assert.True(saved.Studio.Single(t => t.Key == "studio-proof").Completed);
            Assert.False(saved.Studio.Single(t => t.Key == "studio-references").Favorite);
        });
    }

    [Fact]
    public void Overlapping_loads_keep_the_baseline_of_the_restored_board()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var writer = new Gallery(new PlannerTests.Children(loop), FileName);
            var reader = new Gallery(new PlannerTests.Children(loop), FileName);
            await writer.LoadPlanner(default);
            var first = reader.LoadPlanner(default);
            writer.ToggleCompleted("studio-proof");
            var second = reader.LoadPlanner(default);
            await Task.WhenAll(first, second);
            Assert.False(reader.StudioTasks.Items.Single(t => t.Key == "studio-proof").Completed);
            var verifier = new PlannerStore(FileName);
            Assert.True((await verifier.LoadAsync()).Studio.Single(t => t.Key == "studio-proof").Completed);

            reader.ToggleTaskFavorite("studio-references");
            while (reader.Storage.Current == StoragePhase.Saving) await Task.Yield();
            Assert.Equal(StoragePhase.Conflict, reader.Storage.Current);
            var saved = await verifier.LoadAsync();
            Assert.True(saved.Studio.Single(t => t.Key == "studio-proof").Completed);
            Assert.False(saved.Studio.Single(t => t.Key == "studio-references").Favorite);
        });
    }

    [Fact]
    public void Failed_write_preserves_changes_and_retry_persists_the_latest_revision()
    {
        using var loop = new OahuTestLoop();
        loop.Run(async () =>
        {
            var store = new PlannerStore(FileName);
            var gallery = new Gallery(new PlannerTests.Children(loop), FileName);
            await gallery.LoadPlanner(default);
            // A directory at the destination makes atomic replacement fail on every platform.
            Directory.CreateDirectory(FileName);
            gallery.AddTask("Research");
            gallery.ToggleCompleted("studio-proof");
            while (gallery.Storage.Current == StoragePhase.Saving) await Task.Yield();
            Assert.Equal(StoragePhase.WriteFailed, gallery.Storage.Current);
            Assert.Equal("Research", gallery.StudioTasks.Items.Last().Title);

            Directory.Delete(FileName);
            await gallery.RetryWrite();
            Assert.Equal(StoragePhase.Saved, gallery.Storage.Current);
            var copy = await store.LoadAsync();
            Assert.True(copy.Studio.First().Completed);
            Assert.Equal("Research", copy.Studio.Last().Title);
        });
    }
}
