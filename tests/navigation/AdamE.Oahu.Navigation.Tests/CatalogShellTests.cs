using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Navigation.Tests;

public sealed class CatalogShellTests
{
    private static readonly Visit Catalog = new("a", "Catalog");
    private static readonly Visit Product = new("b", "Product 42");
    private static readonly Visit Reviews = new("c", "Reviews");

    [Fact]
    public void Sign_in_is_replaced_and_Back_returns_to_the_catalog()
    {
        using var app = new App();
        var root = app.Current.Entries[0];
        app.Show(Catalog, new Visit("login", "Sign in"));
        app.Show(Catalog, Product);
        Assert.Equal(1, app.Pages[1].Disposals);
        Assert.Equal(root, app.Current.Entries[0]);
        app.Back();
        Assert.Equal(root, Assert.Single(app.Current.Entries));
        var atRoot = app.Current;
        app.Back();
        Assert.Equal(atRoot, app.Current);
    }

    [Fact]
    public void Popping_a_second_visit_to_the_same_product_preserves_the_first_registration()
    {
        using var app = new App();
        app.Show(Catalog, Product, Product with { Key = "second" });
        var first = app.Current.Entries[1];
        Assert.NotEqual(first.MountId, app.Current.Entries[2].MountId);
        app.Pop(app.Current.Revision, "a", "b");
        Assert.Equal(first, app.Current.Entries[1]);
        Assert.Equal(0, app.Pages[1].Disposals);
        Assert.Equal(1, app.Pages[2].Disposals);
    }

    [Fact]
    public void One_native_observation_settles_a_multiple_pop_inside_the_exporter_call()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var before = app.Messages.Count;
        app.Pop(app.Current.Revision, "a");
        Assert.Equal(before + 1, app.Messages.Count);
        Assert.Single(app.Current.Entries);
        Assert.Equal(["call", "receive", "return"], app.Trace);
        Assert.Equal([0, 1, 1], app.Pages.Select(page => page.Disposals));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_late_pop_cannot_remove_a_replacement_with_different_keys(bool oldRevision)
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var old = app.Current;
        app.Show(Catalog, new Visit("x", "Cart"), new Visit("y", "Checkout"));
        var replacement = app.Current;
        Assert.Equal(old.Entries[0], replacement.Entries[0]);
        Assert.Equal([0, 1, 1, 0, 0], app.Pages.Select(page => page.Disposals));

        app.Pop(oldRevision ? old.Revision : replacement.Revision, "a", "b");

        Assert.Equal(replacement with { Revision = replacement.Revision + 1 }, app.Current);
        Assert.Equal([0, 1, 1, 0, 0], app.Pages.Select(page => page.Disposals));
    }

    [Fact]
    public void A_current_prefix_cannot_identify_the_gesture_that_caused_it()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        app.Show(Catalog, new Visit("x", "Cart"), new Visit("y", "Checkout"));

        // This could be a new swipe on y or a swipe on c that finished after replacement.
        // The inputs are identical. The surface must resolve that ambiguity before reporting a pop.
        app.Pop(app.Current.Revision, "a", "x");
        Assert.Equal(["a", "x"], app.Current.Entries.Select(entry => entry.Key));
        Assert.Equal(1, app.Pages[^1].Disposals);
    }

    [Fact]
    public void A_deferred_native_request_retains_the_old_revision_and_cannot_pop_the_new_top()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var applied = app.Current;
        app.Show(Catalog, new Visit("x", "Cart"), new Visit("y", "Checkout"));
        var replacement = app.Current;
        app.Back(applied.Revision);
        Assert.Equal(replacement, app.Current);
        app.Back();
        Assert.Equal(["a", "x"], app.Current.Entries.Select(entry => entry.Key));
    }

    [Fact]
    public void Two_distinct_pop_observations_expose_the_intermediate_destination()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var before = app.Messages.Count;
        app.Pop(app.Current.Revision, "a", "b");
        app.Pop(app.Current.Revision, "a");
        Assert.Equal([2, 1], app.Messages.Skip(before).Select(path => path.Entries.Count));
    }

    [Fact]
    public void Empty_or_unchanged_native_keys_reassert_the_path_without_retiring_visits()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.Pop(before.Revision);
        app.Pop(app.Current.Revision, "a", "b");
        Assert.Equal(before with { Revision = before.Revision + 2 }, app.Current);
        Assert.All(app.Pages, page => Assert.Equal(0, page.Disposals));
    }

    [Fact]
    public void Reattachment_preserves_keys_but_rejects_the_old_surfaces_otherwise_valid_pop()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var old = app.Current;
        app.Loop.Run(app.Shell.Reattach);
        var fresh = app.Current;
        Assert.Equal(old.Entries.Select(e => e.Key), fresh.Entries.Select(e => e.Key));
        Assert.Empty(old.Entries.Select(e => e.MountId).Intersect(fresh.Entries.Select(e => e.MountId)));
        Assert.Equal([1, 1, 0, 0], app.Pages.Select(page => page.Disposals));
        app.Pop(old.Revision, "a");
        Assert.Equal(fresh with { Revision = fresh.Revision + 1 }, app.Current);
    }

    [Fact]
    public void A_new_shell_reconstructs_the_visits_from_application_data()
    {
        Visit[] saved;
        using (var app = new App())
        {
            app.Show(Catalog, Product, Reviews);
            saved = app.Shell.Save();
        }

        using var restored = new App(saved);
        Assert.Equal(["a", "b", "c"], restored.Current.Entries.Select(e => e.Key));
        Assert.Equal(["Catalog", "Product 42", "Reviews"], restored.Pages.Select(page => page.Title.Current));
    }

    [Fact]
    public void Unsaved_edits_prevent_a_Back_request_before_any_native_change()
    {
        using var app = new App();
        var editor = new Visit("edit", "Edit");
        app.Show(Catalog, editor with { HasEdits = true });
        var guarded = app.Current;
        Assert.Equal("edit", Assert.Single(guarded.GuardedKeys));
        app.Back();
        Assert.Equal(guarded, app.Current);
        app.Show(Catalog, editor);
        Assert.Empty(app.Current.GuardedKeys);
        Assert.Equal(guarded.Entries, app.Current.Entries);
        app.Back();
        Assert.Single(app.Current.Entries);
    }

    [Fact]
    public void A_menu_bypass_reasserts_the_guarded_visit_without_destroying_the_edit()
    {
        using var app = new App();
        app.Show(Catalog, Product with { HasEdits = true }, Reviews);
        var prior = app.Current;
        app.Pop(prior.Revision, "a");
        Assert.Equal(prior with { Revision = prior.Revision + 1 }, app.Current);
        Assert.All(app.Pages, page => Assert.Equal(0, page.Disposals));

        app.Back();
        Assert.Equal(["a", "b"], app.Current.Entries.Select(entry => entry.Key));
        var guarded = app.Current;
        app.Back();
        Assert.Equal(guarded, app.Current);
        Assert.Equal(0, app.Pages[1].Disposals);
    }

    [Fact]
    public void A_returning_visit_after_two_replacements_needs_a_fresh_registration()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var applied = app.Current;
        var checkout = new Visit("y", "Checkout");
        app.Show(Catalog, new Visit("x", "Cart"), checkout);
        var pending = app.Current;
        app.Show(Catalog, Product, checkout);
        var latest = app.Current;
        Assert.NotEqual(applied.Entries[1].MountId, latest.Entries[1].MountId);
        Assert.Equal(pending.Entries[2], latest.Entries[2]);
        Assert.Equal([0, 1, 1, 1, 0, 0], app.Pages.Select(page => page.Disposals));
        app.Back(applied.Revision);
        app.Back(pending.Revision);
        Assert.Equal(latest, app.Current);
        app.Back();
        Assert.Equal(latest.Entries[1], app.Current.Entries[1]);
        Assert.Equal(OahuMountState.Open, app.Pages[^1].Mount.State);
    }

    [Fact]
    public void A_lost_registration_is_replaced_without_changing_the_visit()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var old = app.Current;
        app.Pages[1].Mount.Dispose();
        Assert.Throws<ArgumentException>(() => app.Shell.Show(Catalog, Product with { Destination = "Different product" }));
        Assert.Equal(old, app.Current);
        Assert.Equal(2, app.Pages.Count);
        app.Show(Catalog, Product);
        Assert.Equal(old.Entries[0], app.Current.Entries[0]);
        Assert.Equal(old.Entries[1].Key, app.Current.Entries[1].Key);
        Assert.NotEqual(old.Entries[1].MountId, app.Current.Entries[1].MountId);
        Assert.Equal(OahuMountState.Open, app.Pages[^1].Mount.State);
    }

    [Fact]
    public void A_registration_lost_while_assembling_a_path_prevents_publication()
    {
        using var app = new App();
        var original = app.Current;
        app.OnMounted = () =>
        {
            if (app.Pages.Count == 3)
                app.Pages[1].Mount.Dispose();
        };
        Assert.Throws<InvalidOperationException>(() => app.Shell.Show(Catalog, Product, Reviews));
        app.Loop.RunPosted();
        Assert.Equal(original, app.Current);
        Assert.Equal([0, 1, 1], app.Pages.Select(page => page.Disposals));
    }

    [Fact]
    public void Failed_creation_retires_only_newly_acquired_mounts()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var prior = app.Current;
        app.FailDestination = "Checkout";
        Assert.Throws<InvalidOperationException>(() =>
            app.Shell.Show(Catalog, new Visit("x", "Cart"), new Visit("y", "Checkout")));
        app.Loop.RunPosted();
        Assert.Equal(prior, app.Current);
        Assert.Equal([0, 0, 1], app.Pages.Select(page => page.Disposals));
        app.Back();
        Assert.Single(app.Current.Entries);
    }

    [Fact]
    public void Canonically_equivalent_keys_are_distinct_on_both_sides_of_the_wire()
    {
        using var app = new App();
        const string composed = "\u00e9", decomposed = "e\u0301";
        app.Show(Catalog, Product with { Key = composed }, Product with { Key = decomposed });
        Assert.Equal(["a", composed, decomposed], app.Current.Entries.Select(entry => entry.Key));
        app.Pop(app.Current.Revision, "a", decomposed);
        Assert.Equal(3, app.Current.Entries.Count);
        app.Pop(app.Current.Revision, "a", composed);
        Assert.Equal(["a", composed], app.Current.Entries.Select(entry => entry.Key));
    }

    [Fact]
    public void Lossy_keys_are_rejected_before_creating_mounts()
    {
        using var app = new App();
        foreach (var invalid in new[] { "", "a\0b", "\ud800", "a\udc00" })
            Assert.Throws<ArgumentException>(() => app.Shell.Show(Catalog, Product with { Key = invalid }));
        Assert.Single(app.Pages);
        app.Show(Catalog, Product with { Key = "\U0001F680" });
        Assert.Equal("\U0001F680", app.Current.Entries[1].Key);
    }

    [Fact]
    public void Invalid_paths_do_not_touch_the_live_surface()
    {
        using var app = new App();
        var prior = app.Current;
        Assert.Throws<ArgumentException>(() => app.Shell.Show());
        Assert.Throws<ArgumentException>(() => app.Shell.Show(Catalog, Catalog));
        Assert.Throws<ArgumentException>(() => app.Shell.Show(Product with { Key = Catalog.Key }));
        Assert.Equal(prior, app.Current);
        Assert.Single(app.Pages);
    }

    [Fact]
    public void A_skipped_snapshot_cannot_repurpose_a_retired_visit_key()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var y = new Visit("y", "Checkout");
        app.Show(Catalog, new Visit("x", "Cart"), y);
        var prior = app.Current;
        var acquired = app.Pages.Count;

        Assert.Throws<ArgumentException>(() =>
            app.Shell.Show(Catalog, Product with { Destination = "Another product" }, y));

        Assert.Equal(prior, app.Current);
        Assert.Equal(acquired, app.Pages.Count);
    }

    [Fact]
    public void A_newer_request_during_mount_wins_and_retires_only_the_abandoned_registrations()
    {
        using var app = new App();
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            app.Shell.Show(Catalog, new Visit("x", "Newer"));
        };
        app.Show(Catalog, Product, Reviews);

        Assert.Equal(["a", "x"], app.Current.Entries.Select(entry => entry.Key));
        Assert.Equal([0, 1, 0], app.Pages.Select(page => page.Disposals));
        Assert.Equal(app.Pages[2].Mount.Id, app.Current.Entries[1].MountId);

        // The abandoned product was never published, so its key is still free.
        app.Show(Catalog, Product with { Destination = "Different product" });
        Assert.Equal("Different product", app.Pages[^1].Title.Current);
    }

    [Fact]
    public void Reattaching_again_during_replacement_publishes_only_the_last_surfaces_mounts()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            app.Shell.Reattach();
        };

        app.Loop.Run(app.Shell.Reattach);

        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal([1, 1, 1, 0, 0], app.Pages.Select(page => page.Disposals));
        Assert.Equal([new Entry("a", app.Pages[3].Mount.Id), new Entry("b", app.Pages[4].Mount.Id)],
            app.Current.Entries);
        Assert.Same(app.Pages[0].Model, app.Pages[3].Model);
        Assert.Same(app.Pages[1].Model, app.Pages[4].Model);
    }

    [Fact]
    public void A_surface_that_never_settles_releases_all_attempts_and_can_be_retried()
    {
        using var app = new App();
        var before = app.Current;
        app.OnMounted = () =>
        {
            // Stop the test itself from looping if the retry limit is lost.
            if (app.Pages.Count <= 101)
                app.Shell.Reattach();
        };

        var failure = Assert.Throws<InvalidOperationException>(app.Shell.Reattach);
        app.Loop.RunPosted();
        Assert.Contains("surface kept changing", failure.Message, StringComparison.Ordinal);
        Assert.Equal(before, app.Current);
        Assert.Equal(101, app.Pages.Count);
        Assert.All(app.Pages.Skip(1), page => Assert.Equal(1, page.Disposals));

        app.OnMounted = null;
        app.Show(Catalog);
        Assert.NotEqual(before.Entries[0].MountId, app.Current.Entries[0].MountId);
        Assert.Same(app.Pages[0].Model, app.Pages[^1].Model);
    }

    [Fact]
    public void A_throwing_mount_callback_releases_the_registration_before_propagating_the_failure()
    {
        using var app = new App();
        var before = app.Current;
        app.FailDestination = Reviews.Destination;
        app.OnMounted = () => app.Shell.Show(Catalog, Reviews);

        var failure = Assert.Throws<InvalidOperationException>(() => app.Shell.Show(Catalog, Product));
        app.Loop.RunPosted();

        Assert.Equal("Simulated screen creation failure.", failure.Message);
        Assert.Equal(before, app.Current);
        Assert.Equal([0, 1], app.Pages.Select(page => page.Disposals));
    }

    [Fact]
    public void A_mount_callback_cannot_change_the_path_after_validation()
    {
        using var app = new App();
        Visit[] requested = [Catalog, Product];
        app.OnMounted = () => requested[0] = Catalog with { Destination = "Cart" };

        app.Show(requested);

        Assert.Equal("Cart", requested[0].Destination);
        var saved = app.Shell.Save();
        Assert.Equal([Catalog, Product], saved);
        var committed = app.Current;
        app.Show(saved);
        Assert.Equal(committed.Entries, app.Current.Entries);
        Assert.Equal(2, app.Pages.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_edits_protect_a_visit_during_a_mount(bool observed)
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.Pages[0].Mount.Dispose();
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            if (observed)
                app.Shell.ObservedPop(new PopObservation(before.Revision, ["a"]));
            else
                app.Shell.RequestBack(before.Revision);
        };

        app.Show(Catalog, Product with { HasEdits = true });

        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal(["a", "b"], app.Current.Entries.Select(entry => entry.Key));
        Assert.Equal("b", Assert.Single(app.Current.GuardedKeys));
        Assert.Equal(before.Entries[1], app.Current.Entries[1]);
        Assert.Equal(0, app.Pages[1].Disposals);
    }

    [Fact]
    public void Back_over_an_unguarded_visit_keeps_pending_edits_on_a_retained_visit()
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var before = app.Current;
        app.Pages[0].Mount.Dispose();
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            app.Shell.RequestBack(before.Revision);
        };

        // The pending order differs from the one to which Back applies.
        app.Show(Catalog, Reviews, Product with { HasEdits = true });

        Assert.Equal(["a", "b"], app.Current.Entries.Select(entry => entry.Key));
        Assert.Equal("b", Assert.Single(app.Current.GuardedKeys));
        Assert.Equal(before.Entries[1], app.Current.Entries[1]);
        var guarded = app.Current;
        app.Back();
        Assert.Equal(guarded, app.Current);
    }

    [Fact]
    public void A_new_path_during_reattachment_also_replaces_the_old_surfaces_mounts()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            app.Shell.Show(Catalog, Product, Reviews);
        };

        app.Loop.Run(app.Shell.Reattach);

        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal(["a", "b", "c"], app.Current.Entries.Select(entry => entry.Key));
        Assert.Equal([1, 1, 1, 0, 0, 0], app.Pages.Select(page => page.Disposals));
        Assert.Equal(app.Pages.Skip(3).Select(page => (long?)page.Mount.Id),
            app.Current.Entries.Select(entry => entry.MountId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repair_during_a_mount_preserves_the_requested_path(bool reattach)
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        var cart = new Visit("x", "Cart", HasEdits: true);
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            if (reattach)
                app.Shell.Reattach();
            else
                app.Shell.ObservedPop(new PopObservation(before.Revision - 1, ["a"]));
        };

        app.Show(Catalog, cart);

        Assert.Equal(["a", "x"], app.Current.Entries.Select(entry => entry.Key));
        Assert.Equal("x", Assert.Single(app.Current.GuardedKeys));
        Assert.Equal([Catalog, cart], app.Shell.Save());
        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal(reattach, before.Entries[0].MountId != app.Current.Entries[0].MountId);
        Assert.Equal(1, app.Pages[1].Disposals);
        Assert.Equal(app.Pages.Where(page => page.Disposals == 0).Select(page => (long?)page.Mount.Id),
            app.Current.Entries.Select(entry => entry.MountId));
    }

    [Fact]
    public void A_current_pop_during_a_mount_takes_precedence_over_the_requested_path()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.OnMounted = () =>
        {
            app.OnMounted = null;
            app.Shell.ObservedPop(new PopObservation(before.Revision, ["a"]));
        };

        app.Show(Catalog, new Visit("x", "Cart"));

        Assert.Equal(before.Entries[0], Assert.Single(app.Current.Entries));
        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal([0, 1, 1], app.Pages.Select(page => page.Disposals));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_deferred_pop_repair_reasserts_the_committed_visits_once_if_the_request_fails(bool reattach)
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.OnMounted = () =>
        {
            app.Shell.ObservedPop(new PopObservation(before.Revision - 1, ["a"]));
            if (reattach && app.Pages.Count == 3)
                app.Shell.Reattach();
        };
        app.FailDestination = Reviews.Destination;

        var failure = Assert.Throws<InvalidOperationException>(() => app.Shell.Show(Catalog, new Visit("x", "Cart"), Reviews));
        Assert.Equal("Simulated screen creation failure.", failure.Message);
        app.Loop.RunPosted();

        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal(["a", "b"], app.Current.Entries.Select(entry => entry.Key));
        if (reattach)
            Assert.All(app.Current.Entries, entry => Assert.Null(entry.MountId));
        else
            Assert.Equal(before.Entries, app.Current.Entries);
        Assert.All(app.Pages.Skip(2), page => Assert.Equal(1, page.Disposals));
    }

    [Fact]
    public void Failed_reattachment_still_replaces_the_old_registrations_on_the_next_show()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.FailDestination = Product.Destination;

        Assert.Throws<InvalidOperationException>(app.Shell.Reattach);
        app.Loop.RunPosted();
        Assert.Equal(before, app.Current);
        Assert.Equal([0, 0, 1], app.Pages.Select(page => page.Disposals));

        app.FailDestination = null;
        app.Show(Catalog, Product);

        Assert.Empty(before.Entries.Select(e => e.MountId).Intersect(app.Current.Entries.Select(e => e.MountId)));
        Assert.Equal([1, 1, 1, 0, 0], app.Pages.Select(page => page.Disposals));
        Assert.Same(app.Pages[0].Model, app.Pages[3].Model);
        Assert.Same(app.Pages[1].Model, app.Pages[4].Model);
        var fresh = app.Current;
        app.Show(Catalog, Product);
        Assert.Equal(fresh.Entries, app.Current.Entries);
        Assert.Equal(5, app.Pages.Count);
    }

    [Fact]
    public void A_guarded_page_keeps_its_model_when_the_registration_is_replaced()
    {
        using var app = new App();
        app.Show(Catalog, Product with { HasEdits = true });
        var editor = app.Pages[1];
        app.Loop.Run(app.Shell.Reattach);
        Assert.Same(editor.Model, app.Pages[^1].Model);
        Assert.Equal("b", Assert.Single(app.Current.GuardedKeys));
        Assert.NotEqual(editor.Mount.Id, app.Current.Entries[1].MountId);
        var guarded = app.Current;
        app.Back();
        Assert.Equal(guarded, app.Current);
    }

    [Fact]
    public void A_stale_observation_remounts_a_lost_registration_before_reasserting_the_path()
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.Pages[1].Mount.Dispose();

        app.Pop(before.Revision - 1, "a");

        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal(before.Entries[0], app.Current.Entries[0]);
        Assert.Same(app.Pages[1].Model, app.Pages[2].Model);
        Assert.Equal(new Entry("b", app.Pages[2].Mount.Id), app.Current.Entries[1]);
        Assert.Equal(OahuMountState.Open, app.Pages[2].Mount.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_failed_remount_reasserts_the_committed_visits_and_marks_the_missing_screen(bool current)
    {
        using var app = new App();
        app.Show(Catalog, Product, Reviews);
        var before = app.Current;
        app.Pages[1].Mount.Dispose();
        app.FailDestination = Product.Destination;

        app.Pop(current ? before.Revision : before.Revision - 1, "a", "b");

        var failure = Assert.Single(app.Loop.TakeFailures());
        Assert.Equal("Simulated screen creation failure.", failure.Exception.Message);
        Assert.Equal(["call", "receive", "return"], app.Trace);
        Assert.Equal(before.Revision + 1, app.Current.Revision);
        Assert.Equal([before.Entries[0], new Entry("b", null), before.Entries[2]], app.Current.Entries);
        Assert.Equal([0, 1, 0], app.Pages.Select(page => page.Disposals));

        app.FailDestination = null;
        app.Pop(app.Current.Revision, "a", "b");
        Assert.Equal([before.Entries[0], new Entry("b", app.Pages[^1].Mount.Id)], app.Current.Entries);
        Assert.Equal([0, 1, 1, 0], app.Pages.Select(page => page.Disposals));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Disposal_during_creation_abandons_the_path_and_prevents_future_mounts(bool reattach)
    {
        using var app = new App();
        app.Show(Catalog, Product);
        var before = app.Current;
        app.OnMounted = app.Shell.Dispose;
        if (reattach)
            app.Loop.Run(app.Shell.Reattach);
        else
            app.Show(new Visit("x", "Cart"), new Visit("y", "Checkout"));

        Assert.Equal(before, app.Current);
        Assert.Equal([1, 1, 1], app.Pages.Select(page => page.Disposals));
        Assert.Throws<ObjectDisposedException>(() => app.Shell.Show(Catalog));
        Assert.Throws<ObjectDisposedException>(app.Shell.Reattach);
        Assert.Throws<ObjectDisposedException>(() => app.Shell.RequestBack(before.Revision));
        Assert.Throws<ObjectDisposedException>(() => app.Shell.ObservedPop(new PopObservation(before.Revision, ["a"])));
        Assert.Equal(3, app.Pages.Count);
    }

    // Stand in for native transport only. Exercise the real generated exporter, loop and child registrations.
    private sealed class App : IDisposable, IOahuSink
    {
        private readonly OahuExporter _exporter;
        public OahuTestLoop Loop { get; } = new();
        public CatalogShell Shell { get; }
        public List<Registration> Pages { get; } = [];
        public List<PathSnapshot> Messages { get; } = [];
        public List<string> Trace { get; } = [];
        public PathSnapshot Current => Messages[^1];
        public string? FailDestination { get; set; }
        public Action? OnMounted { get; set; }

        public App(params Visit[] restored)
        {
            Shell = new CatalogShell(Mount, restored);
            _exporter = OahuExporter.Create<IAppShell>(Shell);
            _exporter.Connect(this);
            _exporter.Subscribe(0);
        }

        private OahuMount Mount(ICatalogPage page)
        {
            if (page.Title.Current == FailDestination)
                throw new InvalidOperationException("Simulated screen creation failure.");
            var registration = new Registration(Loop, page);
            Pages.Add(registration);
            try
            {
                OnMounted?.Invoke();
                return registration.Mount;
            }
            catch
            {
                // The shell takes ownership only after the factory returns.
                registration.Mount.Dispose();
                throw;
            }
        }

        public void Show(params Visit[] visits) => Loop.Run(() => Shell.Show(visits));

        public void Pop(long revision, params string[] keys)
        {
            var writer = new OahuWriter();
            writer.WriteLong(revision);
            writer.WriteList<string>([.. keys], static (w, key) => w.WriteString(key));
            Trace.Clear();
            Trace.Add("call");
            _exporter.Run(0, writer.WrittenSpan);
            Trace.Add("return");
            Loop.RunPosted();
        }

        public void Back(long? appliedRevision = null)
        {
            var writer = new OahuWriter();
            writer.WriteLong(appliedRevision ?? Current.Revision);
            _exporter.Run(1, writer.WrittenSpan);
            Loop.RunPosted();
        }

        public void Complete(long call) => Assert.Fail("The shell has no asynchronous calls.");

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            var reader = new OahuReader(message);
            var revision = reader.ReadLong();
            var entries = reader.ReadList(static (ref OahuReader r) => new Entry(r.ReadString(), r.ReadPresence() ? r.ReadLong() : null));
            var guarded = reader.ReadList(static (ref OahuReader r) => r.ReadString());
            reader.EnsureEnd();
            Messages.Add(new PathSnapshot(revision, entries, guarded));
            Trace.Add("receive");
        }

        public void Dispose()
        {
            _exporter.Dispose();
            Shell.Dispose();
            Loop.RunPosted();
            Loop.Finish();
            Assert.All(Pages, page => Assert.Equal(1, page.Disposals));
        }
    }

    private sealed class Registration : IDisposable
    {
        public Registration(OahuTestLoop loop, ICatalogPage page)
        {
            Model = page;
            Mount = loop.Mount<ICatalogPage>(page, this);
        }

        public OahuMount Mount { get; }
        public ICatalogPage Model { get; }
        public IOahuState<string> Title => Model.Title;
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }
}
