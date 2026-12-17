using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// Where a failure came from: each failure the loop reports names its contract and the member the screen ran, or no
/// member for a screen's close and the screen's own token, whatever runs when it is reported.
/// </summary>
public sealed class ExporterFailureOriginTests
{
    private const string Contract = "OriginsViewModel";

    private const int Save = 0;
    private const int Load = 1;
    private const int Fetch = 2;
    private const int EditTitle = 3;
    private const int Watch = 4;
    private const int Outer = 5;
    private const int Unnamed = 6;

    private const int Title = 0;

    private static readonly byte[] NoValue = [];

    [Fact]
    public void A_method_that_throws_names_its_contract_and_member()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(Save, NoValue);

        var failure = Assert.Single(host.Failures.Reports);
        Assert.Same(screen.ViewModel.SaveFailure, failure.Exception);
        AssertFrom(failure, "save");
    }

    [Fact]
    public void A_member_an_exporter_gives_no_name_is_named_by_its_number()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(Unnamed, NoValue);

        AssertFrom(Assert.Single(host.Failures.Reports), "6");
    }

    [Fact]
    public void A_task_that_fails_in_a_later_pass_names_the_member_that_started_it_not_the_one_running_then()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Run(Load, NoValue);

        // Another member runs, and the task fails inside it: the report waits for its own pass.
        var broke = new IOException("Load broke.");
        screen.ViewModel.Running = () => screen.ViewModel.Loading.SetException(broke);
        screen.Exporter.Run(Save, NoValue);
        host.Dispatcher.RunPosted();

        Assert.Collection(host.Failures.Reports,
            save => AssertFrom(save, "save"),
            load =>
            {
                Assert.Same(broke, load.Exception);
                AssertFrom(load, "load");
            });
    }

    [Fact]
    public void A_task_that_fails_after_its_exporter_was_disposed_and_collected_still_names_its_member()
    {
        using var host = new LoopHarness();
        var (loading, exporter) = StartLoadAndDispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(exporter.IsAlive, "The running task kept its exporter.");

        loading.SetException(new IOException("Load broke."));
        host.Dispatcher.RunPosted();

        AssertFrom(Assert.Single(host.Failures.Reports), "load");
    }

    [Fact]
    public void A_cancelled_call_that_ends_with_a_failure_names_its_member()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Connect(new NoSink());

        Assert.False(screen.Exporter.RunAwaited(Fetch, 7, NoValue));
        screen.Exporter.Cancel(7);
        var broke = new IOException("Fetch broke as it stopped.");
        screen.ViewModel.Fetching.SetException(broke);
        host.Dispatcher.RunPosted();

        var failure = Assert.Single(host.Failures.Reports);
        Assert.Same(broke, failure.Exception);
        AssertFrom(failure, "fetch");
    }

    [Fact]
    public void An_edit_that_throws_names_its_editable()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(EditTitle, IntBytes(5));

        var failure = Assert.Single(host.Failures.Reports);
        Assert.Same(screen.ViewModel.EditFailure, failure.Exception);
        AssertFrom(failure, "title");
    }

    [Fact]
    public void A_callback_on_a_calls_token_that_throws_as_the_call_is_cancelled_names_the_calls_member()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Connect(new NoSink());

        Assert.False(screen.Exporter.RunAwaited(Watch, 3, NoValue));
        screen.Exporter.Cancel(3);

        var failure = Assert.Single(host.Failures.Reports);
        Assert.Same(screen.ViewModel.CallbackFailure, failure.Exception);
        AssertFrom(failure, "watch");
    }

    [Fact]
    public void A_callback_on_a_calls_token_that_throws_as_a_standalone_exporter_is_disposed_names_the_calls_member()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Connect(new NoSink());

        Assert.False(screen.Exporter.RunAwaited(Watch, 3, NoValue));
        screen.Exporter.Dispose();

        AssertFrom(Assert.Single(host.Failures.Reports), "watch");
    }

    [Fact]
    public void A_callback_on_the_screens_token_that_throws_as_the_exporter_is_disposed_names_no_member()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // A plain run is given the screen's token, which every member's method shares.
        screen.Exporter.Run(Watch, NoValue);
        screen.Exporter.Dispose();

        var failure = Assert.Single(host.Failures.Reports);
        Assert.Same(screen.ViewModel.CallbackFailure, failure.Exception);
        AssertFrom(failure, member: null);
    }

    [Fact]
    public void A_nested_call_names_its_own_member_and_does_not_change_the_outer_calls_name()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Nested = () => screen.Exporter.Run(Save, NoValue);

        screen.Exporter.Run(Outer, NoValue);

        Assert.Collection(host.Failures.Reports,
            inner => AssertFrom(inner, "save"),
            outer =>
            {
                Assert.Same(screen.ViewModel.OuterFailure, outer.Exception);
                AssertFrom(outer, "outer");
            });
    }

    [Fact]
    public void A_screens_close_that_fails_names_its_contract_and_no_member()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var broke = new InvalidOperationException("Owned broke.");
        var owner = screen.Exporter.CreateOwnedScreen(new Provider(), static _ => { }, new Owned(() => throw broke));

        owner.Dispose();

        var failure = Assert.Single(host.Failures.Reports);
        Assert.Same(broke, Assert.Single(Assert.IsType<AggregateException>(failure.Exception).InnerExceptions));
        AssertFrom(failure, member: null);
    }

    [Fact]
    public void A_fault_names_the_stream_by_contract_and_name()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Connect(new NoSink());
        screen.Exporter.Subscribe(Title);
        screen.Exporter.Subscribe(Title);

        Assert.Equal($"Stream 0 ({Contract}.title) is subscribed already.", Assert.Single(host.Sink.Faults).Message);
    }

    [Fact]
    public void A_fault_names_the_member_by_contract_and_name()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(Save, [1]);

        Assert.StartsWith(
            $"Member 0 ({Contract}.save)'s argument is not its value", Assert.Single(host.Sink.Faults).Message);
    }

    private static void AssertFrom(OahuFailure failure, string? member)
    {
        Assert.Equal(Contract, failure.ContractName);
        Assert.Equal(member, failure.MemberName);
    }

    // In a method of its own, so that nothing on the test's stack keeps the exporter.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (TaskCompletionSource Loading, WeakReference Exporter) StartLoadAndDispose()
    {
        var screen = new Screen();
        screen.Exporter.Run(Load, NoValue);
        screen.Exporter.Dispose();
        return (screen.ViewModel.Loading, new WeakReference(screen.Exporter));
    }

    private static byte[] IntBytes(int value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteInt(value)).ToArray();

    private sealed class Screen
    {
        public Screen() => Exporter = new OriginsExporter(ViewModel);

        public ViewModel ViewModel { get; } = new();

        public OriginsExporter Exporter { get; }
    }

    private sealed class ViewModel
    {
        public ViewModel() =>
            Title = new EditableSource<int>(0, (_, _) => throw EditFailure);

        public Exception SaveFailure { get; } = new InvalidOperationException("Save broke.");

        public Exception EditFailure { get; } = new InvalidOperationException("The edit broke.");

        public Exception CallbackFailure { get; } = new InvalidOperationException("The callback broke.");

        public Exception OuterFailure { get; } = new InvalidOperationException("Outer broke.");

        public TaskCompletionSource Loading { get; } = new();

        public TaskCompletionSource Fetching { get; } = new();

        public EditableSource<int> Title { get; }

        public Action? Running { get; set; }

        public Action? Nested { get; set; }

        public void SaveIt()
        {
            Running?.Invoke();
            throw SaveFailure;
        }

        public Task LoadIt() => Loading.Task;

        public Task FetchIt(CancellationToken token) => Fetching.Task;

        public Task WatchIt(CancellationToken token)
        {
            token.Register(() => throw CallbackFailure);
            return new TaskCompletionSource().Task;
        }

        public void OuterIt()
        {
            Nested?.Invoke();
            throw OuterFailure;
        }

        public void Unnamed() => throw new InvalidOperationException("Unnamed broke.");
    }

    private sealed class OriginsExporter(ViewModel viewModel) : OahuExporter(Contract, 0x4F524947494E5331UL)
    {
        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Title => Forward(stream, viewModel.Title, static (writer, value) => writer.WriteInt(value)),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case Save:
                    Call(argument, viewModel.SaveIt);
                    break;
                case Load:
                    CallTask(argument, viewModel.LoadIt);
                    break;
                case Fetch:
                    CallTask(argument, viewModel.FetchIt);
                    break;
                case EditTitle:
                    CallEdit<int>(argument, static (ref OahuReader reader) => reader.ReadInt(), Title, viewModel.Title);
                    break;
                case Watch:
                    CallTask(argument, viewModel.WatchIt);
                    break;
                case Outer:
                    Call(argument, viewModel.OuterIt);
                    break;
                case Unnamed:
                    Call(argument, viewModel.Unnamed);
                    break;
            }
        }

        protected override string? MemberName(int member) => member switch
        {
            Save => "save",
            Load => "load",
            Fetch => "fetch",
            EditTitle => "title",
            Watch => "watch",
            Outer => "outer",
            _ => null,
        };

        protected override string? StreamName(int stream) => stream == Title ? "title" : null;
    }

    private sealed class NoSink : IOahuSink
    {
        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
        }

        public void Complete(long call)
        {
        }
    }

    private sealed class Provider : IOahuScreenProvider<Provider>, IOahuSink
    {
        public ulong ContractHash => 0x4F524947494E5331UL;

        public Provider CreateScreen(OahuExporter exporter)
        {
            exporter.Connect(this);
            return this;
        }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
        }

        public void Complete(long call)
        {
        }
    }

    private sealed class Owned(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
