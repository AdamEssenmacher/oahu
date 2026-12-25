using AdamE.Oahu.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>What <see cref="OahuMountView{TContract}"/> finds and shows, and when a mount's resources wait for it.</summary>
[Collection(ConsoleOutput.Collection)]
public sealed class MountViewTests : IDisposable
{
    private readonly List<string> _log = [];
    private readonly List<OahuFailure> _failures = [];
    private readonly ComponentHarness _harness = new();
    private readonly Dictionary<string, LoggedBook> _books = [];
    private Action<string>? _onTitle;

    public MountViewTests() => _harness.Initializer.Start(new OahuHostOptions { OnFailure = _failures.Add });

    private MountRegistry Mounts => _harness.Initializer.Mounts;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void A_view_shows_the_mounts_view_model_and_its_changes()
    {
        var mount = MountBook("Emma");
        _harness.Show(new Page { Content = builder => AddView(builder, mount.Id) });
        Assert.Equal(["created Emma", "shows Emma"], Taken());

        _books["Emma"].Source.Set("Emma, revised");
        _harness.Pump.RunAll();

        Assert.Equal(["shows Emma, revised"], Taken());
    }

    [Fact]
    public void An_unknown_ID_a_closed_one_and_another_contracts_render_nothing()
    {
        var open = MountBook("Emma");
        var closed = MountBook("Persuasion");
        closed.Dispose();
        Taken();

        _harness.Show(new Page
        {
            Content = builder =>
            {
                AddView(builder, 0);
                AddView(builder, open.Id + 100);
                AddView(builder, closed.Id);
                AddOtherView(builder, open.Id);
            },
        });

        Assert.Empty(Taken());
        Assert.Empty(_harness.Unhandled);

        // The view of the other contract took no use, so nothing is held back.
        open.Dispose();
        Assert.Equal(["disposed Emma"], Taken());
    }

    [Fact]
    public void One_view_for_each_contract_on_the_same_ID_shows_the_one_it_is()
    {
        var mount = MountBook("Emma");

        _harness.Show(new Page
        {
            Content = builder =>
            {
                AddOtherView(builder, mount.Id);
                AddView(builder, mount.Id);
            },
        });

        Assert.Equal(["created Emma", "shows Emma"], Taken());
    }

    [Fact]
    public void Before_there_is_a_loop_a_view_renders_nothing()
    {
        using var harness = new ComponentHarness();

        harness.Show(new Page { Content = builder => AddView(builder, 1) });

        Assert.Empty(_log);
        Assert.Null(harness.Initializer.Loop);
        Assert.Empty(harness.Unhandled);
    }

    [Fact]
    public void Another_ID_makes_new_children_and_gives_the_old_use_back()
    {
        var first = MountBook("Emma");
        var second = MountBook("Persuasion");
        var shown = first.Id;
        var page = new Page { Content = builder => AddView(builder, shown) };
        _harness.Show(page);
        page.Render();
        Assert.Equal(["created Emma", "shows Emma", "shows Emma"], Taken());

        shown = second.Id;
        page.Render();
        // The order of the two in a batch is Blazor's.
        Assert.Equal(
            ["closed Emma", "created Persuasion", "shows Persuasion", "unsubscribed Emma"], Taken().Order());

        // The old use is given back at the end of the next drain, so nothing is held back after it.
        _harness.Pump.RunAll();
        first.Dispose();
        Assert.Equal(["disposed Emma"], Taken());
        second.Dispose();
        Assert.Empty(Taken());
    }

    // Blazor creates the component after the view in the same render, and aborts the batch as that fails. The view has its
    // new ID then, and its own render, which removes the old content, stays queued until the next batch.
    [Theory]
    [InlineData(typeof(ThrowingView))]
    [InlineData(typeof(InjectedView))]
    public void Owned_waits_for_the_old_content_when_Blazor_aborts_the_batch_that_changes_the_ID(Type failing)
    {
        var first = MountBook("Emma");
        var second = MountBook("Persuasion");
        var shown = first.Id;
        var isShown = true;
        var fails = false;
        var page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView(builder, shown);
                if (!fails)
                    return;
                builder.OpenComponent(3, failing);
                builder.CloseComponent();
            },
        };
        _harness.Show(page);
        Taken();

        first.Dispose();
        shown = second.Id;
        fails = true;
        page.Render();
        _harness.Pump.RunAll();
        Assert.Single(_harness.Unhandled);
        // Neither unsubscribed nor disposed.
        Assert.Empty(Taken());

        fails = false;
        page.Render();
        Assert.Equal(["unsubscribed Emma", "closed Emma", "created Persuasion"], Taken()[..3]);
        _harness.Pump.RunAll();
        Assert.Equal(["disposed Emma"], Taken());

        isShown = false;
        page.Render();
        _harness.Pump.RunAll();
        Taken();

        // No use of the second mount is left either.
        second.Dispose();
        Assert.Equal(["disposed Persuasion"], Taken());
        Assert.Single(_harness.Unhandled);
        Assert.Empty(_failures);
    }

    [Fact]
    public void Owned_waits_until_the_children_have_unsubscribed_and_closed()
    {
        var mount = MountBook("Emma");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView(builder, mount.Id);
            },
        };
        _harness.Show(page);
        Taken();

        mount.Dispose();
        _harness.Pump.RunAll();
        Assert.Equal(OahuMountState.Closed, mount.State);
        Assert.Empty(_harness.Initializer.Loop!.OpenScreens);
        Assert.Empty(Taken());

        // The view goes on showing it.
        _books["Emma"].Source.Set("Emma, revised");
        _harness.Pump.RunAll();
        page.Render();
        Assert.Equal(["shows Emma, revised", "shows Emma, revised"], Taken());

        isShown = false;
        page.Render();
        Assert.Equal(["unsubscribed Emma", "closed Emma"], Taken());
        _harness.Pump.RunAll();
        Assert.Equal(["disposed Emma"], Taken());
        Assert.Empty(_failures);
    }

    [Fact]
    public void After_the_close_a_new_view_finds_nothing_and_the_old_one_goes_on()
    {
        var mount = MountBook("Emma");
        var views = 1;
        var page = new Page
        {
            Content = builder =>
            {
                for (var view = 0; view < views; view++)
                    AddView(builder, mount.Id);
            },
        };
        _harness.Show(page);
        mount.Dispose();
        Taken();

        views = 2;
        page.Render();

        Assert.Equal(["shows Emma"], Taken());
    }

    [Fact]
    public void Owned_waits_for_the_last_of_several_views()
    {
        var mount = MountBook("Emma");
        var views = 2;
        var page = new Page
        {
            Content = builder =>
            {
                for (var view = 0; view < views; view++)
                    AddView(builder, mount.Id);
            },
        };
        _harness.Show(page);
        mount.Dispose();

        views = 1;
        page.Render();
        _harness.Pump.RunAll();
        Assert.DoesNotContain("disposed Emma", Taken());

        views = 0;
        page.Render();
        _harness.Pump.RunAll();
        Assert.Equal("disposed Emma", Taken()[^1]);
    }

    [Fact]
    public void A_view_removed_before_the_close_holds_nothing_back()
    {
        var mount = MountBook("Emma");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView(builder, mount.Id);
            },
        };
        _harness.Show(page);
        isShown = false;
        page.Render();
        _harness.Pump.RunAll();
        Assert.DoesNotContain("disposed Emma", Taken());

        mount.Dispose();

        Assert.Equal(["disposed Emma"], Taken());
    }

    // The library's scope holds a database and then an open book, which may use the database until it is disposed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shown_childs_owned_is_disposed_in_its_place_in_the_parents_scope(bool closedBeforeRemoval)
    {
        ILibraryViewModel? library = null;
        var mount = Mounts.Mount<ILibraryViewModel>(scope =>
        {
            scope.Add(new LoggedResource("database", _log));
            return library = new Library(scope, title => MountBook(title));
        });
        library!.Open("Emma");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView<ILibraryViewModel>(builder, mount.Id, shown => inner => AddPath(inner, shown));
            },
        };
        _harness.Show(page);
        Taken();

        isShown = false;
        if (closedBeforeRemoval)
            mount.Dispose();
        page.Render();
        mount.Dispose();
        _harness.Pump.RunAll();

        Assert.Equal(["unsubscribed Emma", "closed Emma", "disposed Emma", "disposed database"], Taken());
    }

    // The library closes first and then pops its book, so the scope finds the book's mount closed already. The book opens
    // in the library's factory or after it.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_child_closed_after_its_parent_is_disposed_before_the_parents_older_resources(
        bool closedBeforeRemoval, bool openedInFactory)
    {
        ILibraryViewModel? library = null;
        var mount = Mounts.Mount<ILibraryViewModel>(scope =>
        {
            scope.Add(new LoggedResource("database", _log));
            library = new Library(scope, title => MountBook(title));
            if (openedInFactory)
                library.Open("Emma");
            return library;
        });
        if (!openedInFactory)
            library!.Open("Emma");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView<ILibraryViewModel>(builder, mount.Id, shown => inner => AddPath(inner, shown));
            },
        };
        _harness.Show(page);
        Taken();

        isShown = false;
        if (!closedBeforeRemoval)
            page.Render();
        mount.Dispose();
        library!.PopTo(0);
        if (closedBeforeRemoval)
            page.Render();
        _harness.Pump.RunAll();

        Assert.Equal(["unsubscribed Emma", "closed Emma", "disposed Emma", "disposed database"], Taken());
        Assert.Empty(_failures);
    }

    [Fact]
    public void Mounts_closed_after_their_views_left_are_disposed_in_the_order_they_closed()
    {
        var emma = MountBook("Emma");
        var persuasion = MountBook("Persuasion");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (!isShown)
                    return;
                AddView(builder, emma.Id);
                AddView(builder, persuasion.Id);
            },
        };
        _harness.Show(page);
        isShown = false;
        page.Render();
        Taken();

        persuasion.Dispose();
        emma.Dispose();
        Assert.Empty(Taken());
        _harness.Pump.RunAll();

        Assert.Equal(["disposed Persuasion", "disposed Emma"], Taken());
    }

    // The library's scope may use what the older mount owns. The library closes first, then the older mount, and then the
    // book, if at all. The scope waits for the book, and the older mount still goes after the scope.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_older_mount_closed_after_a_scope_is_disposed_after_it(bool closesBook)
    {
        var older = MountBook("Persuasion");
        ILibraryViewModel? library = null;
        var mount = Mounts.Mount<ILibraryViewModel>(scope =>
        {
            scope.Add(new LoggedResource("database", _log));
            return library = new Library(scope, title => MountBook(title));
        });
        if (closesBook)
            library!.Open("Emma");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (!isShown)
                    return;
                AddView(builder, older.Id);
                AddView<ILibraryViewModel>(builder, mount.Id, shown => inner => AddPath(inner, shown));
            },
        };
        _harness.Show(page);
        isShown = false;
        page.Render();
        Taken();

        mount.Dispose();
        older.Dispose();
        library!.PopTo(0);
        Assert.Empty(Taken());
        _harness.Pump.RunAll();

        string[] book = closesBook ? ["disposed Emma"] : [];
        Assert.Equal([.. book, "disposed database", "disposed Persuasion"], Taken());
        Assert.Empty(_failures);
    }

    // The host cannot tell two unrelated scopes from a parent and its child, so the newer one goes first in both orders.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_two_unrelated_scopes_the_newer_is_disposed_first(bool newerClosesFirst)
    {
        var older = MountScope("Emma");
        var newer = MountScope("Persuasion");
        var page = ShowPage(out var shown, older.Id, newer.Id);

        foreach (var mount in newerClosesFirst ? [newer, older] : new[] { older, newer })
            mount.Dispose();
        shown.Clear();
        page.Render();
        Taken();
        _harness.Pump.RunAll();

        Assert.Equal(["disposed Persuasion", "disposed Emma"], Taken());
        Assert.Empty(_failures);
    }

    // Each scope waits for the next, so what the parent waits for waits too.
    [Fact]
    public void Nested_scopes_closed_parent_first_are_disposed_from_the_innermost()
    {
        OahuMount? child = null;
        OahuMount? grandchild = null;
        var parent = MountScope("parent", outer => child = outer.Add(MountScope(
            "child", inner => grandchild = inner.Add(MountScope("grandchild")))));
        var page = ShowPage(out var shown, parent.Id, child!.Id, grandchild!.Id);

        parent.Dispose();
        child.Dispose();
        grandchild.Dispose();
        shown.Clear();
        page.Render();
        Taken();
        _harness.Pump.RunAll();

        Assert.Equal(["disposed grandchild", "disposed child", "disposed parent"], Taken());
        Assert.Empty(_failures);
    }

    // The newer mount has two views and loses one of them with the scope's, so it gives a use back and has one left. The
    // view that stays is the first, because the views have no keys.
    [Fact]
    public void A_scope_does_not_wait_for_a_newer_mount_that_a_view_still_shows()
    {
        var scope = MountScope("Emma");
        var newer = MountBook("Persuasion");
        var page = ShowPage(out var shown, newer.Id, scope.Id, newer.Id);

        newer.Dispose();
        scope.Dispose();
        shown.RemoveRange(1, 2);
        page.Render();
        Taken();
        _harness.Pump.RunAll();
        Assert.Equal(["disposed Emma"], Taken());

        shown.Clear();
        page.Render();
        _harness.Pump.RunAll();
        Assert.Equal(["unsubscribed Persuasion", "closed Persuasion", "disposed Persuasion"], Taken());
        Assert.Empty(_failures);
    }

    // Each scope waits for every one begun after it, so the oldest waits through all the others. What owns no scope waits
    // for nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Many_mounts_closed_oldest_first_are_disposed_newest_first_only_if_they_own_scopes(bool ownsScopes)
    {
        string[] titles = [.. Enumerable.Range(1, 200).Select(static number => $"Book {number}")];
        OahuMount[] mounts = [.. titles.Select(title => ownsScopes ? MountScopedBook(title) : MountBook(title))];
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (!isShown)
                    return;
                foreach (var mount in mounts)
                    AddView(builder, mount.Id);
            },
        };
        _harness.Show(page);
        isShown = false;
        page.Render();
        Taken();

        foreach (var mount in mounts)
            mount.Dispose();
        Assert.Empty(Taken());
        _harness.Pump.RunAll();

        var disposed = titles.Select(static title => $"disposed {title}");
        Assert.Equal(ownsScopes ? disposed.Reverse() : disposed, Taken());
        Assert.Empty(_failures);
    }

    // As docs/child-screens.md shows a path of mixed contracts. Two siblings with one key would throw at the second
    // render.
    [Fact]
    public void Views_of_several_contracts_share_a_keyed_element_for_each_ID()
    {
        var first = MountBook("Emma");
        var second = MountBook("Persuasion");
        List<long> path = [first.Id, second.Id];
        var page = new Page
        {
            Content = builder =>
            {
                foreach (var id in path)
                {
                    builder.OpenElement(0, "div");
                    builder.SetKey(id);
                    builder.OpenRegion(1);
                    AddView(builder, id);
                    builder.CloseRegion();
                    builder.OpenRegion(2);
                    AddOtherView(builder, id);
                    builder.CloseRegion();
                    builder.CloseElement();
                }
            },
        };
        _harness.Show(page);
        page.Render();
        Assert.Empty(_harness.Unhandled);
        Taken();

        path.Remove(first.Id);
        page.Render();

        // The second book keeps its component.
        Assert.Equal(["closed Emma", "shows Persuasion", "unsubscribed Emma"], Taken().Order());
        Assert.Empty(_harness.Unhandled);
    }

    // The state is a stub that delivers inside the child's lifecycle method: after the parent's render was built, and
    // before its after-render call.
    [Fact]
    public void A_delivery_inside_a_render_batch_renders_the_parent()
    {
        var state = new StubState();
        var child = new Script { OnInitialized = _ => state.Observer!.OnNext(1) };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(state, value => _log.Add($"delivered {value}")),
            OnAfterRender = _ => _log.Add("after render"),
            Text = () => $"{state.Current}",
            Child = () => child,
        };

        _harness.Show(parent);
        Assert.Equal(["delivered 1", "after render"], Taken());
        Assert.Equal(["0"], parent.Renders);

        _harness.Pump.RunAll();
        Assert.Equal(["after render"], Taken());
        Assert.Equal(["0", "1"], parent.Renders);
    }

    // A child's lifecycle method changes what the parent shows and mounts a book, after the parent's render was built.
    // The mount leaves the change to the next turn, which runs after the render batch.
    [Fact]
    public void A_change_made_before_a_mount_inside_a_render_batch_renders_the_parent()
    {
        var state = new StateSource<int>(0);
        var child = new Script
        {
            OnInitialized = _ =>
            {
                state.Set(1);
                MountBook("Emma");
            },
        };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(state, value => _log.Add($"delivered {value}")),
            Text = () => $"{state.Current}",
            Child = () => child,
        };

        _harness.Show(parent);
        Assert.Empty(Taken());

        _harness.Pump.RunAll();
        Assert.Equal(["delivered 1"], Taken());
        Assert.Equal(["0", "1"], parent.Renders);
    }

    // The view model and the host's call are those of docs/child-screens.md.
    [Fact]
    public void The_library_runs_unchanged_and_pops_several_books_in_one_call()
    {
        var (library, mount) = ShowLibrary();
        library.Open("Emma");
        library.Open("Persuasion");
        library.Open("Lady Susan");
        _harness.Pump.RunAll();
        Assert.Equal(
            ["created Emma", "created Lady Susan", "created Persuasion", "shows Emma", "shows Lady Susan", "shows Persuasion"],
            Taken().Order());
        Assert.Equal(4, _harness.Initializer.Loop!.OpenScreens.Count);

        library.PopTo(1);
        Assert.Empty(Taken());
        Assert.Equal(2, _harness.Initializer.Loop.OpenScreens.Count);
        _harness.Pump.RunAll();

        // The library closed the newest first, and what the mounts own is disposed in that order.
        Assert.Equal(
            [
                "unsubscribed Persuasion", "closed Persuasion", "unsubscribed Lady Susan", "closed Lady Susan",
                "shows Emma",
                "disposed Lady Susan", "disposed Persuasion",
            ],
            Taken());
        Assert.Single(library.Path.Current);
        Assert.Empty(_harness.Unhandled);
        Assert.Empty(_failures);
        mount.Dispose();
    }

    [Fact]
    public void Closing_the_parents_scope_waits_for_the_views_of_parent_and_children()
    {
        var mount = MountLibrary();
        var isShown = true;
        ILibraryViewModel? library = null;
        var page = new Page
        {
            Content = builder =>
            {
                if (!isShown)
                    return;
                AddView<ILibraryViewModel>(builder, mount.Id, shown => inner =>
                {
                    library = shown;
                    AddPath(inner, shown);
                });
            },
        };
        _harness.Show(page);
        library!.Open("Emma");
        page.Render();
        _harness.Pump.RunAll();
        Assert.Contains("created Emma", Taken());

        // The scope is held back too, so the book is still open and shown.
        mount.Dispose();
        _harness.Pump.RunAll();
        Assert.Single(_harness.Initializer.Loop!.OpenScreens);
        Assert.Empty(Taken());

        isShown = false;
        page.Render();
        _harness.Pump.RunAll();

        Assert.Equal(["unsubscribed Emma", "closed Emma", "disposed Emma"], Taken());
        Assert.Empty(_harness.Initializer.Loop.OpenScreens);
    }

    [Fact]
    public void A_mount_can_be_closed_from_a_callback_of_the_component_that_shows_it()
    {
        ILibraryViewModel? library = null;
        _onTitle = _ =>
        {
            _log.Add("pops");
            library!.PopTo(0);
        };
        (library, _) = ShowLibrary();
        library.Open("Emma");
        _harness.Pump.RunAll();
        Taken();

        _books["Emma"].Source.Set("Emma, revised");
        _harness.Pump.RunAll();

        Assert.Equal(["pops", "unsubscribed Emma", "closed Emma", "disposed Emma"], Taken());
        Assert.Empty(_harness.Unhandled);
        Assert.Empty(_harness.Pump.Faults);
        Assert.Empty(_failures);
    }

    // The callback renders the page itself, inside the drain that delivers to it, so the use ends in that same drain.
    [Fact]
    public void A_view_removed_inside_a_delivery_gives_its_use_back_after_the_batch()
    {
        var mount = default(OahuMount);
        var page = default(Page);
        var isShown = true;
        _onTitle = _ =>
        {
            isShown = false;
            mount!.Dispose();
            page!.Render();
            _log.Add("callback ends");
        };
        mount = MountBook("Emma");
        page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView(builder, mount.Id);
            },
        };
        _harness.Show(page);
        Taken();

        _books["Emma"].Source.Set("Emma, revised");
        _harness.Pump.RunOne();

        Assert.Equal(["unsubscribed Emma", "closed Emma", "callback ends", "disposed Emma"], Taken());
    }

    // As above, with a second component that hears the same change and stays. It may read what the mount owns.
    [Fact]
    public void Owned_waits_for_the_renders_of_the_drain_that_removes_the_view()
    {
        var mount = default(OahuMount);
        var page = default(Page);
        var isShown = true;
        var events = new EventSource<int>();
        var inside = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, _ =>
            {
                isShown = false;
                mount!.Dispose();
                page!.Render();
                _log.Add("callback ends");
            }),
        };
        var beside = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, static _ => { }),
            Text = () =>
            {
                _log.Add("the other shows");
                return "";
            },
        };
        mount = MountBook("Emma");
        page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView<IBookViewModel>(builder, mount.Id, _ => inner => AddScript(inner, inside));
                builder.OpenRegion(3);
                AddScript(builder, beside);
                builder.CloseRegion();
            },
        };
        _harness.Show(page);
        Taken();

        events.Publish(1);
        _harness.Pump.RunOne();

        // The page's render shows the other one too, and then that one's own comes at the end of the drain.
        Assert.Equal(["the other shows", "callback ends", "the other shows", "disposed Emma"], Taken());
        Assert.Empty(_harness.Unhandled);
    }

    // The component's OnClosedAsync never ends in this test.
    [Fact]
    public void Owned_does_not_wait_for_what_OnClosedAsync_awaits()
    {
        var closing = new TaskCompletionSource();
        var script = new Script
        {
            OnClosedAsync = () =>
            {
                _log.Add("closing");
                return new ValueTask(closing.Task);
            },
        };
        var mount = MountBook("Emma");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (isShown)
                    AddView<IBookViewModel>(builder, mount.Id, _ => inner => AddScript(inner, script));
            },
        };
        _harness.Show(page);

        mount.Dispose();
        isShown = false;
        page.Render();
        Assert.Equal(["closing"], Taken());
        _harness.Pump.RunAll();

        Assert.Equal(["disposed Emma"], Taken());
        Assert.Empty(_harness.Unhandled);
    }

    // The use has then not ended, and what the mount owns is never disposed, so Blazor is told.
    [Fact]
    public void A_use_that_cannot_end_because_the_pool_takes_no_drain_is_an_error_that_Blazor_gets()
    {
        var mount = MountBook("Emma");
        var page = ShowPage(out var shown, mount.Id);
        _harness.Pump.Refusal = static () => false;

        shown.Clear();
        page.Render();

        // One from the view and one from its content, each of which has a use.
        var together = Assert.IsType<AggregateException>(Assert.Single(_harness.Unhandled));
        Assert.Equal(2, together.InnerExceptions.Count);
        Assert.All(together.InnerExceptions, static exception => Assert.Equal(
            "The .NET thread pool did not take the mount's work.",
            Assert.IsType<InvalidOperationException>(exception).Message));
    }

    [Fact]
    public void What_a_held_back_disposal_throws_is_a_failure_and_no_fault()
    {
        var thrown = new ArithmeticException();
        var failing = MountBook("Emma", thrown);
        var other = MountBook("Persuasion");
        var isShown = true;
        var page = new Page
        {
            Content = builder =>
            {
                if (!isShown)
                    return;
                AddView(builder, failing.Id);
                AddView(builder, other.Id);
            },
        };
        _harness.Show(page);
        failing.Dispose();
        other.Dispose();
        isShown = false;
        page.Render();
        Assert.Empty(_failures);

        _harness.Pump.RunAll();

        Assert.Equal(["disposed Emma", "disposed Persuasion"], Taken()[^2..]);
        MountTests.AssertTeardownFailure(Assert.Single(_failures), thrown);
        Assert.Empty(_harness.Pump.Faults);
        Assert.Empty(_harness.Unhandled);
    }

    [Fact]
    public void A_component_given_its_view_model_opens_no_screen()
    {
        _harness.Show(new Page { Content = builder => AddBook(builder, new LoggedBook("Emma", _log)) });

        Assert.Equal(["created Emma", "shows Emma"], Taken());
        Assert.Empty(_harness.Initializer.Loop!.OpenScreens);
    }

    private OahuMount MountBook(string title, Exception? failure = null)
    {
        var book = _books[title] = new LoggedBook(title, _log);
        return Mounts.Mount<IBookViewModel>(book, new LoggedResource(title, _log, failure));
    }

    // A book whose mount owns a scope, with a resource and what the test adds to it.
    private OahuMount MountScope(string title, Action<OahuScope>? add = null) => Mounts.Mount<IBookViewModel>(scope =>
    {
        scope.Add(new LoggedResource(title, _log));
        add?.Invoke(scope);
        return _books[title] = new LoggedBook(title, _log);
    });

    // A page with a view for each ID in the list, which the test changes.
    private Page ShowPage(out List<long> shown, params long[] ids)
    {
        List<long> path = [.. ids];
        var page = new Page
        {
            Content = builder =>
            {
                foreach (var id in path)
                    AddView(builder, id);
            },
        };
        _harness.Show(page);
        shown = path;
        return page;
    }

    private OahuMount MountScopedBook(string title) =>
        Mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new LoggedResource(title, _log));
            return new LoggedBook(title, _log);
        });

    private OahuMount MountLibrary() =>
        Mounts.Mount<ILibraryViewModel>(scope => new Library(scope, title => MountBook(title)));

    // A page that shows the library's path and is given its view model, as a root component can hold it.
    private (ILibraryViewModel Library, OahuMount Mount) ShowLibrary()
    {
        ILibraryViewModel? library = null;
        var mount = Mounts.Mount<ILibraryViewModel>(
            scope => library = new Library(scope, title => MountBook(title)));
        _harness.Show(new Page { Path = library!.Path, Content = builder => AddPath(builder, library) });
        return (library, mount);
    }

    private void AddPath(RenderTreeBuilder builder, ILibraryViewModel library)
    {
        foreach (var id in library.Path.Current)
            AddView(builder, id);
    }

    // With no key, as Razor writes the loop of the documentation.
    private void AddView(RenderTreeBuilder builder, long id) =>
        AddView<IBookViewModel>(builder, id, book => inner => AddBook(inner, book));

    private static void AddOtherView(RenderTreeBuilder builder, long id) =>
        AddView<IOtherViewModel>(builder, id, static _ => throw new InvalidOperationException("It found another contract."));

    private static void AddView<TContract>(RenderTreeBuilder builder, long id, RenderFragment<TContract> content)
        where TContract : class
    {
        builder.OpenComponent<OahuMountView<TContract>>(0);
        builder.AddComponentParameter(1, nameof(OahuMountView<>.Id), id);
        builder.AddComponentParameter(2, nameof(OahuMountView<>.ChildContent), content);
        builder.CloseComponent();
    }

    private static void AddScript(RenderTreeBuilder builder, Script script)
    {
        builder.OpenComponent<ScriptedComponent>(0);
        builder.AddComponentParameter(1, nameof(ScriptedComponent.Script), script);
        builder.CloseComponent();
    }

    private void AddBook(RenderTreeBuilder builder, IBookViewModel book)
    {
        builder.OpenComponent<BookView>(0);
        builder.AddComponentParameter(1, nameof(BookView.Book), book);
        builder.AddComponentParameter(2, nameof(BookView.Log), _log);
        builder.AddComponentParameter(3, nameof(BookView.OnTitle), _onTitle);
        builder.CloseComponent();
    }

    private List<string> Taken()
    {
        List<string> taken = [.. _log];
        _log.Clear();
        return taken;
    }
}
