using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Tests;

/// <summary>Mounts, the leases views take on them, and what the end of a run closes.</summary>
public sealed class MountRegistryTests
{
    [Fact]
    public void The_ID_is_local_to_the_run_and_the_exact_contract() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var mounts = host.Mounts;
        var book = new Book("Emma");
        using var mount = mounts.Mount<IBookViewModel>(book, null);
        using var lease = mounts.Resolve<IBookViewModel>(mount.Id);
        Assert.Same(book, lease!.ViewModel);
        Assert.Null(mounts.Resolve<Book>(mount.Id));
        Assert.Null(mounts.Resolve<ILibraryViewModel>(mount.Id));
        Assert.Null(mounts.Resolve<IBookViewModel>(0));
        var other = new MountRegistry(new TerminalGuiThreadHost(null, _ => { }));
        Assert.Null(other.Resolve<IBookViewModel>(mount.Id));
        var snapshot = host.Loop.OpenScreens;
        var screen = Assert.Single(snapshot);
        Assert.Equal(mount.Id, screen.MountId);
        Assert.Equal("BookViewModel", screen.ContractName);
        Assert.Equal(snapshot, host.Host.OpenScreens);

        mount.Dispose();
        Assert.Null(mounts.Resolve<IBookViewModel>(mount.Id));
        Assert.Same(book, lease.ViewModel);
        Assert.Empty(host.Loop.OpenScreens);
        Assert.Single(snapshot);
        Assert.Equal(
            [
                OahuTraceKind.ScreenOpening, OahuTraceKind.ScreenOpened,
                OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed,
            ],
            host.Events.Select(e => e.Kind));
        Assert.All(host.Events, e => Assert.Equal(screen.ScreenId, e.ScreenId));
    });

    [Fact]
    public void Two_views_hold_a_closed_scope_until_both_have_released_it() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var mounts = host.Mounts;
        var closed = new List<string>();
        var mount = mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new Cleanup(() => closed.Add("resource")));
            return new OwnedBook(() => closed.Add("model"));
        });
        var first = mounts.Resolve<IBookViewModel>(mount.Id)!;
        var second = mounts.Resolve<IBookViewModel>(mount.Id)!;
        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        first.Dispose();
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.ViewModel);
        Assert.Empty(closed);
        second.Dispose();
        mount.Dispose();
        Assert.Equal(["model", "resource"], closed);
    });

    [Fact]
    public void A_worker_cannot_release_the_last_view_on_behalf_of_the_ui_thread() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var closed = 0;
        var mount = host.Mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => closed++));
        var lease = host.Mounts.Resolve<IBookViewModel>(mount.Id)!;
        mount.Dispose();
        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(lease.Dispose));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(0, closed);
        lease.Dispose();
        Assert.Equal(1, closed);
    });

    [Fact]
    public void Releasing_the_view_leaves_the_mount_available_until_its_owner_closes_it() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var closed = 0;
        var mount = host.Mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => closed++));
        host.Mounts.Resolve<IBookViewModel>(mount.Id)!.Dispose();
        host.Mounts.Resolve<IBookViewModel>(mount.Id)!.Dispose();
        Assert.Equal(0, closed);
        mount.Dispose();
        mount.Dispose();
        Assert.Equal(1, closed);
    });

    [Fact]
    public void Closing_the_root_closes_the_stack_and_withdraws_even_a_book_still_in_use() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var mounts = host.Mounts;
        var closed = new List<string>();
        var mount = mounts.Mount<ILibraryViewModel>(scope => new Library(scope, title =>
            mounts.Mount<IBookViewModel>(new Book(title), new Cleanup(() => closed.Add(title)))));
        var root = mounts.Resolve<ILibraryViewModel>(mount.Id)!;
        root.ViewModel.Open("Emma");
        root.ViewModel.Open("Persuasion");
        var path = root.ViewModel.Path.Current;
        var book = mounts.Resolve<IBookViewModel>(path[0])!;
        root.Dispose();
        mount.Dispose();
        Assert.Empty(host.Loop.OpenScreens);
        Assert.Null(mounts.Resolve<IBookViewModel>(path[0]));
        Assert.Equal(["Persuasion"], closed);
        book.Dispose();
        Assert.Equal(["Persuasion", "Emma"], closed);
    });

    [Fact]
    public void Construction_failures_dispose_resources_without_masking_the_original_exception() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var original = new IOException();
        var cleanup = new FormatException();
        var error = Assert.Throws<IOException>(() => host.Mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new Cleanup(() => throw cleanup));
            throw original;
        }));
        Assert.Same(original, error);
        var failure = Assert.Single(host.Failures);
        Assert.Same(cleanup, failure.Exception);
        Assert.Equal("BookViewModel", failure.ContractName);

        var closed = 0;
        Assert.Throws<InvalidOperationException>(
            () => host.Mounts.Mount<object>(new object(), new Cleanup(() => closed++)));
        Assert.Equal(1, closed);
        Assert.Empty(host.Loop.OpenScreens);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cleanup_failure_is_reported_once_whether_delayed_or_immediate(bool delayed) => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var error = new IOException();
        var mount = host.Mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => throw error));
        var lease = delayed ? host.Mounts.Resolve<IBookViewModel>(mount.Id) : null;
        mount.Dispose();
        lease?.Dispose();
        lease?.Dispose();
        var failure = Assert.Single(host.Failures);
        Assert.Same(error, Assert.IsType<AggregateException>(failure.Exception).InnerException);
        Assert.Equal("BookViewModel", failure.ContractName);
        Assert.Empty(host.Loop.OpenScreens);
    });

    [Fact]
    public void The_end_of_a_run_closes_what_is_still_mounted_newest_first_while_the_loop_is_the_threads() =>
        UiThread.Run(() =>
        {
            var host = new ManualHost();
            var closed = new List<string>();
            void Note(string what) => closed.Add(what + (host.Loop.IsDisposed ? " after the loop" : ""));
            var first = host.Mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => Note("Emma")));
            var second = host.Mounts.Mount<IBookViewModel>(new Book("Persuasion"), new Cleanup(() => Note("Persuasion")));
            var third = host.Mounts.Mount<IBookViewModel>(new Book("Sanditon"), new Cleanup(() => Note("Sanditon")));
            second.Dispose();
            Assert.Equal(["Persuasion"], closed);
            var held = host.Mounts.Resolve<IBookViewModel>(first.Id)!;

            host.End();
            Assert.Equal(["Persuasion", "Sanditon"], closed);
            Assert.Equal(OahuMountState.Closed, first.State);
            Assert.Equal(OahuMountState.Closed, third.State);
            Assert.Equal(
                [
                    OahuTraceKind.ScreenClosed, OahuTraceKind.ScreenClosed, OahuTraceKind.ScreenClosed,
                ],
                host.Events.Select(e => e.Kind).Where(kind => kind == OahuTraceKind.ScreenClosed));

            // A view that outlived the run still releases its lease, and the resource closes then.
            held.Dispose();
            Assert.Equal(["Persuasion", "Sanditon", "Emma after the loop"], closed);
            first.Dispose();
            third.Dispose();
            Assert.Empty(host.Failures);
            Assert.Empty(host.Ended);
        });

    [Fact]
    public void A_mount_takes_the_native_side_down_then_the_exporter_then_what_the_host_owns() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var steps = new List<string>();
        var book = new Book("Emma");
        var mount = host.Mounts.Mount<IBookViewModel>(book, new Cleanup(() => steps.Add("owned")));
        var lease = host.Mounts.Resolve<IBookViewModel>(mount.Id)!;
        host.Events.Clear();
        var trace = host.Events;

        mount.Dispose();
        // The ID was withdrawn at the request, and the exporter closed before the screen was traced as closed.
        Assert.Null(host.Mounts.Resolve<IBookViewModel>(mount.Id));
        Assert.Equal([OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed], trace.Select(e => e.Kind));
        Assert.Empty(steps);
        lease.Dispose();
        Assert.Equal(["owned"], steps);
    });

    private sealed class OwnedBook(Action close) : IBookViewModel, IDisposable
    {
        public IOahuState<string> Title { get; } = new StateSource<string>("Emma");
        public void Dispose() => close();
    }
}
