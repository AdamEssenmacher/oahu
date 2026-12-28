using AdamE.Oahu.Generated.Tests;
using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.WinUI.Tests;

public sealed class MountRegistryTests : IDisposable
{
    private readonly List<OahuFailure> _failures = [];
    private readonly List<OahuTraceEvent> _events = [];
    private readonly OahuLoop _loop;
    private readonly MountRegistry _mounts;

    public MountRegistryTests()
    {
        var host = new WinUIThreadHost(_ => true,
            new OahuHostOptions { OnFailure = _failures.Add, OnTrace = _events.Add }, e => throw e);
        _loop = host.CreateLoop();
        _mounts = new MountRegistry(host);
    }

    public void Dispose() => _loop.Dispose();

    [Fact]
    public void The_ID_is_local_to_the_registry_and_the_exact_contract()
    {
        var book = new Book("Emma");
        using var mount = _mounts.Mount<IBookViewModel>(book, null);
        using var lease = _mounts.Resolve<IBookViewModel>(mount.Id);
        Assert.Same(book, lease!.ViewModel);
        Assert.Null(_mounts.Resolve<Book>(mount.Id));
        Assert.Null(_mounts.Resolve<ILibraryViewModel>(mount.Id));
        Assert.Null(_mounts.Resolve<IBookViewModel>(0));
        var other = new MountRegistry(new WinUIThreadHost(_ => true, null, e => throw e));
        Assert.Null(other.Resolve<IBookViewModel>(mount.Id));
        var snapshot = _loop.OpenScreens;
        var screen = Assert.Single(snapshot);
        Assert.Equal(mount.Id, screen.MountId);
        Assert.Equal("BookViewModel", screen.ContractName);

        mount.Dispose();
        Assert.Null(_mounts.Resolve<IBookViewModel>(mount.Id));
        Assert.Same(book, lease.ViewModel);
        Assert.Empty(_loop.OpenScreens);
        Assert.Single(snapshot);
        Assert.Equal([OahuTraceKind.ScreenOpening, OahuTraceKind.ScreenOpened,
            OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed], _events.Select(e => e.Kind));
        Assert.All(_events, e => Assert.Equal(screen.ScreenId, e.ScreenId));
    }

    [Fact]
    public void Two_views_hold_a_closed_scope_until_both_have_released_it()
    {
        var closed = new List<string>();
        var mount = _mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new Cleanup(() => closed.Add("resource")));
            return new OwnedBook(() => closed.Add("model"));
        });
        var first = _mounts.Resolve<IBookViewModel>(mount.Id)!;
        var second = _mounts.Resolve<IBookViewModel>(mount.Id)!;
        mount.Dispose();
        Assert.Equal(OahuMountState.Closed, mount.State);
        first.Dispose();
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.ViewModel);
        Assert.Empty(closed);
        second.Dispose();
        mount.Dispose();
        Assert.Equal(["model", "resource"], closed);
    }

    [Fact]
    public void A_worker_cannot_release_the_last_view_on_behalf_of_the_dispatcher()
    {
        int closed = 0;
        var mount = _mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => closed++));
        var lease = _mounts.Resolve<IBookViewModel>(mount.Id)!;
        mount.Dispose();
        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(lease.Dispose));
        worker.Start();
        worker.Join();
        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(0, closed);
        lease.Dispose();
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Releasing_the_view_leaves_the_mount_available_until_its_owner_closes_it()
    {
        int closed = 0;
        var mount = _mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => closed++));
        _mounts.Resolve<IBookViewModel>(mount.Id)!.Dispose();
        _mounts.Resolve<IBookViewModel>(mount.Id)!.Dispose();
        Assert.Equal(0, closed);
        mount.Dispose();
        mount.Dispose();
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Closing_the_root_closes_the_stack_and_withdraws_even_a_book_still_in_use()
    {
        var closed = new List<string>();
        var mount = _mounts.Mount<ILibraryViewModel>(scope => new Library(scope, title =>
            _mounts.Mount<IBookViewModel>(new Book(title), new Cleanup(() => closed.Add(title)))));
        var root = _mounts.Resolve<ILibraryViewModel>(mount.Id)!;
        root.ViewModel.Open("Emma");
        root.ViewModel.Open("Persuasion");
        var path = root.ViewModel.Path.Current;
        var book = _mounts.Resolve<IBookViewModel>(path[0])!;
        root.Dispose();
        mount.Dispose();
        Assert.Empty(_loop.OpenScreens);
        Assert.Null(_mounts.Resolve<IBookViewModel>(path[0]));
        Assert.Equal(["Persuasion"], closed);
        book.Dispose();
        Assert.Equal(["Persuasion", "Emma"], closed);
    }

    [Fact]
    public void Construction_failures_dispose_resources_without_masking_the_original_exception()
    {
        var original = new IOException();
        var cleanup = new FormatException();
        var error = Assert.Throws<IOException>(() => _mounts.Mount<IBookViewModel>(scope =>
        {
            scope.Add(new Cleanup(() => throw cleanup));
            throw original;
        }));
        Assert.Same(original, error);
        var failure = Assert.Single(_failures);
        Assert.Same(cleanup, failure.Exception);
        Assert.Equal("BookViewModel", failure.ContractName);
        int closed = 0;
        Assert.Throws<InvalidOperationException>(() => _mounts.Mount<object>(new object(), new Cleanup(() => closed++)));
        Assert.Equal(1, closed);
        Assert.Empty(_loop.OpenScreens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cleanup_failure_is_reported_once_whether_delayed_or_immediate(bool delayed)
    {
        var error = new IOException();
        var mount = _mounts.Mount<IBookViewModel>(new Book("Emma"), new Cleanup(() => throw error));
        var lease = delayed ? _mounts.Resolve<IBookViewModel>(mount.Id) : null;
        mount.Dispose();
        lease?.Dispose();
        lease?.Dispose();
        var failure = Assert.Single(_failures);
        Assert.Same(error, Assert.IsType<AggregateException>(failure.Exception).InnerException);
        Assert.Equal("BookViewModel", failure.ContractName);
        Assert.Empty(_loop.OpenScreens);
    }

    private sealed class OwnedBook(Action close) : IBookViewModel, IDisposable
    {
        public IOahuState<string> Title { get; } = new StateSource<string>("Emma");
        public void Dispose() => close();
    }

    private sealed class Cleanup(Action close) : IDisposable
    {
        public void Dispose() => close();
    }
}
