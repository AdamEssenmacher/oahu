using System.Text;
using AdamE.Oahu.Testing.Previews;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// Capture: each fixture is called on its own test loop, its screen is opened by a stand-in that subscribes every
/// stream, and the replay of each state, editable and keyed list is written as JSON. Every bad fixture is reported.
/// </summary>
public sealed class OahuPreviewsTests
{
    // The whole fixtures assembly: a state of a string and of null, an editable of a string and of an empty one, a
    // keyed list of two rows and of none, and an event stream, which is left out. One fixture takes the loop, and one
    // awaits as its view model is made. The previews are in ordinal order of their IDs.
    [Fact]
    public void The_capture_of_an_assembly_is_these_bytes()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture(typeof(TasksPreviews).Assembly, output);

        var hash = RegisteredContract.Read(typeof(ITasksViewModel)).Model.Hash.ToString("x16", null);
        string Preview(string id, string title, string name, string note, string draft, string tasks) =>
            $$"""{"id":"{{id}}","title":"{{title}}","name":"{{name}}","source":"AdamE.Oahu.Testing.Previews.TasksPreviews.{{name}}","contract":{"name":"AdamE.Oahu.Testing.Previews.ITasksViewModel","assembly":"AdamE.Oahu.Testing.Previews","hash":"{{hash}}"},"streams":[{"number":0,"value":"{{note}}"},{"number":1,"value":"{{draft}}"},{"number":3,"value":"{{tasks}}"}]}""";

        var expected =
            """{"version":1,"previews":[""" +
            Preview("TasksViewModel.Loaded", "Loaded", "Loaded", Note("Loaded"), Draft(""), EmptyList) + "," +
            Preview("TasksViewModel.Nothing_yet", "Nothing yet", "Nothing_yet", Note(null), Draft(""), EmptyList) + "," +
            Preview("tasks-seeded", "Two tasks", "Seeded", Note("Due today"), Draft("Buy milk"), SeededList) +
            "]}\n";
        Assert.Equal(expected, Encoding.UTF8.GetString(output.ToArray()));
    }

    [Fact]
    public void A_fixture_that_throws_is_reported_with_what_it_threw()
    {
        var thrown = Fails(typeof(Throws));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Throws.Broken (CounterViewModel.Broken): it threw " +
            "System.InvalidOperationException as it was called: The fixture broke.",
            thrown.Message);
        Assert.Same(Throws.Thrown, thrown.InnerException);
    }

    [Fact]
    public void A_fixture_whose_screen_faults_the_loop_is_reported()
    {
        var thrown = Fails(typeof(Faults));

        Assert.StartsWith(
            Header(1) + "AdamE.Oahu.Testing.Tests.Faults.Unreadable (CounterViewModel.Unreadable): it threw " +
            "AdamE.Oahu.OahuFaultException as its screen was opened:",
            thrown.Message);
        Assert.IsType<OahuFaultException>(thrown.InnerException);
    }

    [Fact]
    public void A_fixture_that_leaves_a_failure_untaken_is_reported()
    {
        var thrown = Fails(typeof(LeavesFailure));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.LeavesFailure.Closes_badly (CounterViewModel.Closes_badly): the " +
            "loop reported a failure: a method or a close threw, or a task failed. " +
            "System.AggregateException: Closing the hosted screen failed. (The resource broke.)",
            thrown.Message);
        Assert.IsType<AggregateException>(thrown.InnerException);
    }

    [Fact]
    public void A_fixture_that_returns_null_is_reported()
    {
        var thrown = Fails(typeof(ReturnsNull));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.ReturnsNull.Nothing (CounterViewModel.Nothing): it returned null.",
            thrown.Message);
        Assert.Null(thrown.InnerException);
    }

    [Fact]
    public void A_fixture_of_a_contract_with_no_registration_is_reported_with_no_ID()
    {
        var thrown = Fails(typeof(Unregistered));

        Assert.Equal(
            Header(2) +
            "AdamE.Oahu.Testing.Tests.Unregistered.Named (named): no exporter is registered for contract " +
            "'AdamE.Oahu.Testing.Tests.IUnregistered'.\n" +
            "AdamE.Oahu.Testing.Tests.Unregistered.Unnamed (no ID): no exporter is registered for contract " +
            "'AdamE.Oahu.Testing.Tests.IUnregistered'.",
            thrown.Message);
    }

    [Fact]
    public void Each_wrong_shape_is_reported_with_every_reason()
    {
        var thrown = Fails(typeof(WrongShapes), typeof(Generic<>));

        Assert.Equal(
            Header(6) +
            "AdamE.Oahu.Testing.Tests.Generic`1.Inside (no ID): it is generic or declared in a generic type; it " +
            "returns 'T', which is not a contract interface.\n" +
            "AdamE.Oahu.Testing.Tests.WrongShapes.Class (no ID): it returns " +
            "'AdamE.Oahu.Testing.Tests.Counter', which is not a contract interface.\n" +
            "AdamE.Oahu.Testing.Tests.WrongShapes.Generic (CounterViewModel.Generic): it is generic or declared in " +
            "a generic type.\n" +
            "AdamE.Oahu.Testing.Tests.WrongShapes.Instance (CounterViewModel.Instance): it is not static.\n" +
            "AdamE.Oahu.Testing.Tests.WrongShapes.Private (CounterViewModel.Private): it is not public.\n" +
            "AdamE.Oahu.Testing.Tests.WrongShapes.Takes_a_number (CounterViewModel.Takes_a_number): it takes " +
            "parameters other than none or one OahuTestLoop.",
            thrown.Message);
    }

    [Fact]
    public void Fixtures_of_one_ID_are_each_reported_and_neither_runs()
    {
        Duplicates.Calls = 0;

        var thrown = Fails(typeof(Duplicates));

        Assert.Equal(
            Header(2) +
            "AdamE.Oahu.Testing.Tests.Duplicates.First (same): its ID is also the ID of " +
            "AdamE.Oahu.Testing.Tests.Duplicates.Second.\n" +
            "AdamE.Oahu.Testing.Tests.Duplicates.Second (same): its ID is also the ID of " +
            "AdamE.Oahu.Testing.Tests.Duplicates.First.",
            thrown.Message);
        Assert.Equal(0, Duplicates.Calls);
    }

    // Each kind of problem in one capture: all are reported, in ordinal order of the fixture, and nothing is written.
    // What several threw is an aggregate, in the same order.
    [Fact]
    public void Several_bad_fixtures_are_reported_together_and_nothing_is_written()
    {
        using var output = new MemoryStream();

        var thrown = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Capture(
            [typeof(Throws), typeof(ReturnsNull), typeof(Faults), typeof(InFlight), typeof(Duplicates), typeof(WrongShapes)],
            output));

        var lines = thrown.Message.Split('\n');
        Assert.Equal(Header(10).TrimEnd('\n'), lines[0]);
        Assert.Equal(
        [
            "AdamE.Oahu.Testing.Tests.Duplicates.First",
            "AdamE.Oahu.Testing.Tests.Duplicates.Second",
            "AdamE.Oahu.Testing.Tests.Faults.Unreadable",
            "AdamE.Oahu.Testing.Tests.ReturnsNull.Nothing",
            "AdamE.Oahu.Testing.Tests.Throws.Broken",
            "AdamE.Oahu.Testing.Tests.WrongShapes.Class",
            "AdamE.Oahu.Testing.Tests.WrongShapes.Generic",
            "AdamE.Oahu.Testing.Tests.WrongShapes.Instance",
            "AdamE.Oahu.Testing.Tests.WrongShapes.Private",
            "AdamE.Oahu.Testing.Tests.WrongShapes.Takes_a_number",
        ], lines[1..].Select(line => line[..line.IndexOf(' ', StringComparison.Ordinal)]));
        var inner = Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.Equal(2, inner.InnerExceptions.Count);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Work_posted_and_a_task_running_after_the_close_are_allowed()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture([typeof(InFlight)], output);

        Assert.False(InFlight.Resumed.Task.IsCompleted);
        Assert.Contains("\"id\":\"CounterViewModel.Waiting\"", Encoding.UTF8.GetString(output.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void The_view_model_is_disposed_after_its_screen_is_closed()
    {
        using var output = new MemoryStream();
        var before = Counts.Disposals;

        OahuPreviews.Capture([typeof(Counts)], output);

        Assert.Equal(before + 1, Counts.Disposals);
        Assert.True(Counts.ClosedBeforeDisposal);
    }

    // The streams of the tasks contract replay these messages: a nullable string as its presence byte then the
    // string, a string as its length and UTF-8 bytes, and a keyed list as one batch of a Clear, tag 4, and an Insert,
    // tag 0, of each row.
    private static string Note(string? value) => Base64(value is null ? [0] : [1, .. Text(value)]);

    private static string Draft(string value) => Base64(Text(value));

    private static readonly string EmptyList = Base64(Batch());

    private static readonly string SeededList = Base64(Batch(("a", "Write"), ("b", "Test")));

    private static byte[] Text(string value) => [.. Varint((uint)Encoding.UTF8.GetByteCount(value)), .. Encoding.UTF8.GetBytes(value)];

    private static byte[] Batch(params (string Key, string Title)[] rows)
    {
        List<byte> bytes = [.. Varint((uint)rows.Length + 1), 4];
        for (var index = 0; index < rows.Length; index++)
            bytes.AddRange([0, .. Varint((uint)index), .. Text(rows[index].Key), .. Text(rows[index].Title)]);
        return [.. bytes];
    }

    private static byte[] Varint(uint value)
    {
        List<byte> bytes = [];
        while (value >= 0x80)
        {
            bytes.Add((byte)(value | 0x80));
            value >>= 7;
        }

        bytes.Add((byte)value);
        return [.. bytes];
    }

    private static string Base64(byte[] bytes) => Convert.ToBase64String(bytes);

    private static string Header(int count) => $"{count} preview fixture(s) could not be captured:\n";

    private static InvalidOperationException Fails(params Type[] types)
    {
        using var output = new MemoryStream();
        var thrown = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Capture(types, output));
        Assert.Equal(0, output.Length);
        return thrown;
    }
}

/// <summary>A view model of the counter contract, which counts its disposals.</summary>
internal sealed class Counter(int count, Action? disposing = null) : ICounterViewModel, IDisposable
{
    public StateSource<int> Count { get; } = new(count);

    IOahuState<int> ICounterViewModel.Count => Count;

    public void Dispose() => disposing?.Invoke();
}

internal static class Throws
{
    public static InvalidOperationException Thrown { get; } = new("The fixture broke.");

    [OahuPreview]
    public static ICounterViewModel Broken() => throw Thrown;
}

internal static class Faults
{
    // The exporter reads the stream's property as the screen subscribes, and what it throws is a fault.
    [OahuPreview]
    public static ICounterViewModel Unreadable() => new Unreadable();
}

internal sealed class Unreadable : ICounterViewModel
{
    public IOahuState<int> Count => throw new InvalidOperationException("The count cannot be read.");
}

internal static class LeavesFailure
{
    // A child mount whose resource throws as the mount closes: the loop reports the failure, and nothing takes it.
    [OahuPreview]
    public static ICounterViewModel Closes_badly(OahuTestLoop loop)
    {
        loop.Mount<IChild>(new Child(), new Owned(() => throw new InvalidOperationException("The resource broke."))).Dispose();
        return new Counter(1);
    }
}

internal static class ReturnsNull
{
    [OahuPreview]
    public static ICounterViewModel Nothing() => null!;
}

internal static class Unregistered
{
    [OahuPreview]
    public static IUnregistered Unnamed() => new Child();

    [OahuPreview("named")]
    public static IUnregistered Named() => new Child();
}

internal sealed class WrongShapes
{
    [OahuPreview]
    public static Counter Class() => new(0);

    [OahuPreview]
    public static ICounterViewModel Generic<T>() => new Counter(0);

    [OahuPreview]
    public ICounterViewModel Instance() => new Counter(0);

    [OahuPreview]
    private static ICounterViewModel Private() => new Counter(0);

    [OahuPreview]
    public static ICounterViewModel Takes_a_number(int number) => new Counter(number);
}

internal static class Generic<T>
{
    [OahuPreview]
    public static T Inside() => default!;
}

internal static class Duplicates
{
    public static int Calls { get; set; }

    [OahuPreview("same")]
    public static ICounterViewModel First()
    {
        Calls++;
        return new Counter(1);
    }

    [OahuPreview("same")]
    public static ICounterViewModel Second()
    {
        Calls++;
        return new Counter(2);
    }
}

internal static class InFlight
{
    // Never set: the view model's task is still waiting after the capture.
    public static TaskCompletionSource Resumed { get; } = new();

    // The view model waits on a task that its disposal completes, so the code after the await is posted to a loop
    // that is ending, and never runs; and it waits on one that never completes.
    [OahuPreview]
    public static ICounterViewModel Waiting()
    {
        var disposed = new TaskCompletionSource();
        var model = new Counter(3, disposed.SetResult);
        _ = Wait(disposed.Task, model);
        _ = Wait(Resumed.Task, model);
        return model;
    }

    private static async Task Wait(Task task, Counter model)
    {
        await task;
        model.Count.Set(4);
    }
}

internal static class Counts
{
    public static int Disposals { get; private set; }

    public static bool ClosedBeforeDisposal { get; private set; }

    [OahuPreview]
    public static ICounterViewModel Disposed() => new Watched();

    // A view model whose state counts its observers, so its disposal can tell whether the screen still observes it.
    private sealed class Watched : ICounterViewModel, IDisposable, IOahuState<int>
    {
        private int _observers;

        public IOahuState<int> Count => this;

        public int Current => 5;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observers++;
            observer.OnNext(Current);
            return new Unsubscriber(this);
        }

        public void Dispose()
        {
            Disposals++;
            ClosedBeforeDisposal = _observers == 0;
        }

        private sealed class Unsubscriber(Watched state) : IDisposable
        {
            public void Dispose() => state._observers--;
        }
    }
}
