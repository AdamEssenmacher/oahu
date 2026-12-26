using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing.Previews;
using AdamE.Oahu.Testing.Tests;
using Xunit;

[assembly: TwiceFirstRegistration]
[assembly: TwiceSecondRegistration]
[assembly: UnreadableRegistration]
[assembly: GarbledRegistration(Signature = "oahu 4 contract Garbled\nstream 0 sometimes Count: int")]
[assembly: MismatchedRegistration(Signature = "oahu 4 contract Mismatched\nstream 0 state Count: int")]
[assembly: SilentRegistration(Signature = "oahu 4 contract Silent\nstream 0 state Count: int")]

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// Capture: each fixture is called on its own test loop, its screen is opened by a stand-in that subscribes every
/// stream, and the replay of each state, editable and keyed list is written as JSON. Every bad fixture is reported.
/// </summary>
public sealed class OahuPreviewsTests
{
    // The whole fixtures assembly: a state of a string and of null, an editable of a string and of an empty one, a
    // keyed list of two rows and of none, and an event stream, which is left out. One fixture takes the loop, one
    // awaits as its view model is made, and one is of a contract nested in a class. The previews are in ordinal order
    // of their IDs.
    [Fact]
    public void The_capture_of_an_assembly_is_these_bytes()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture(typeof(TasksPreviews).Assembly, output);

        var hash = RegisteredContract.Read(typeof(ITasksViewModel)).Model.Hash.ToString("x16", null);
        var badge = RegisteredContract.Read(typeof(Panels.IBadgeViewModel)).Model.Hash.ToString("x16", null);
        string Preview(string id, string title, string name, string note, string draft, string tasks) =>
            $$"""{"id":"{{id}}","title":"{{title}}","name":"{{name}}","source":"AdamE.Oahu.Testing.Previews.TasksPreviews.{{name}}","contract":{"name":"AdamE.Oahu.Testing.Previews.ITasksViewModel","assembly":"AdamE.Oahu.Testing.Previews","hash":"{{hash}}"},"streams":[{"number":0,"value":"{{note}}"},{"number":1,"value":"{{draft}}"},{"number":3,"value":"{{tasks}}"}]}""";

        var expected =
            """{"version":1,"previews":[""" +
            Preview("TasksViewModel.Loaded", "Loaded", "Loaded", Note("Loaded"), Draft(""), EmptyList) + "," +
            Preview("TasksViewModel.Nothing_yet", "Nothing yet", "Nothing_yet", Note(null), Draft(""), EmptyList) + "," +
            $$"""{"id":"badge-new","title":"A new badge","name":"New_badge","source":"AdamE.Oahu.Testing.Previews.BadgePreviews.New_badge","contract":{"name":"AdamE.Oahu.Testing.Previews.Panels+IBadgeViewModel","assembly":"AdamE.Oahu.Testing.Previews","hash":"{{badge}}"},"streams":[{"number":0,"value":"{{Draft("New")}}"}]}""" + "," +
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

    // The fault ends the test loop with the screen open, and the view model is still disposed, once.
    [Fact]
    public void A_fixture_whose_screen_faults_the_loop_is_reported()
    {
        var before = Unreadable.Disposals;

        var thrown = Fails(typeof(Faults));

        Assert.Equal(before + 1, Unreadable.Disposals);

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
            "System.AggregateException: Closing the hosted screen failed. (The resource broke.).",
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
            "parameters other than one OahuTestLoop, one OahuScope, or one of each.",
            thrown.Message);
    }

    // A scope or a loop with another parameter, either of them twice, and either by reference. None is called.
    [Fact]
    public void A_fixture_that_takes_more_than_a_loop_and_a_scope_is_reported()
    {
        const string Reason = "it takes parameters other than one OahuTestLoop, one OahuScope, or one of each.";

        var thrown = Fails(typeof(WrongParameters));

        Assert.Equal(
            Header(4) +
            $"AdamE.Oahu.Testing.Tests.WrongParameters.A_scope_and_a_number (CounterViewModel.A_scope_and_a_number): {Reason}\n" +
            $"AdamE.Oahu.Testing.Tests.WrongParameters.A_scope_by_reference (CounterViewModel.A_scope_by_reference): {Reason}\n" +
            $"AdamE.Oahu.Testing.Tests.WrongParameters.Two_loops (CounterViewModel.Two_loops): {Reason}\n" +
            $"AdamE.Oahu.Testing.Tests.WrongParameters.Two_scopes (CounterViewModel.Two_scopes): {Reason}",
            thrown.Message);
        Assert.Equal(0, WrongParameters.Calls);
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

    // Async void work that the subscription starts throws, and ends the test loop with the screen open. The screen is
    // still closed, which stops its stream, and then the view model is disposed, once. The disposal starts more such
    // work, on the ended loop, and what it throws is dropped.
    [Fact]
    public void A_fixture_whose_async_void_work_throws_is_reported_and_still_closed_and_disposed()
    {
        var before = Posts.Disposals;

        var thrown = Fails(typeof(Posts));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Posts.Throws_later (CounterViewModel.Throws_later): it threw " +
            "System.InvalidOperationException as its screen was opened: The work broke.",
            thrown.Message);
        Assert.Equal("The work broke.", thrown.InnerException?.Message);
        Assert.Equal(before + 1, Posts.Disposals);
        Assert.True(Posts.ClosedBeforeDisposal);
    }

    [Fact]
    public void A_fixture_of_a_contract_with_several_registrations_is_reported()
    {
        var thrown = Fails(typeof(Registrations));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Registrations.Twice (no ID): 2 exporters are registered for " +
            "contract 'AdamE.Oahu.Testing.Tests.ITwice': 'AdamE.Oahu.Testing.Tests.TwiceFirstRegistrationAttribute', " +
            "'AdamE.Oahu.Testing.Tests.TwiceSecondRegistrationAttribute'.",
            thrown.Message);
    }

    // What the registration threw is kept as the cause.
    [Fact]
    public void A_fixture_whose_contract_registrations_cannot_be_read_is_reported_with_the_cause()
    {
        var thrown = Fails(typeof(Registrations.Unreadable));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Registrations+Unreadable.Fixture (no ID): the exporter " +
            "registrations for contract 'AdamE.Oahu.Testing.Tests.IUnreadable' could not be read.",
            thrown.Message);
        Assert.Same(UnreadableRegistrationAttribute.Thrown, thrown.InnerException);
    }

    [Fact]
    public void A_fixture_whose_registration_records_a_signature_that_cannot_be_read_is_reported()
    {
        var thrown = Fails(typeof(Registrations.Garbled));

        Assert.StartsWith(
            Header(1) + "AdamE.Oahu.Testing.Tests.Registrations+Garbled.Fixture (no ID): exporter registration " +
            "'AdamE.Oahu.Testing.Tests.GarbledRegistrationAttribute' for contract " +
            "'AdamE.Oahu.Testing.Tests.IGarbled' records a signature this testing package cannot read, at line 2:",
            thrown.Message);
    }

    [Fact]
    public void A_fixture_with_an_empty_ID_is_reported_with_no_ID()
    {
        var thrown = Fails(typeof(EmptyId));

        Assert.Equal(Header(1) + "AdamE.Oahu.Testing.Tests.EmptyId.Blank (no ID): its ID is empty.", thrown.Message);
    }

    // Its view model's disposal starts async void work that throws, which ends the test loop in the disposal's run:
    // the view model is disposed once.
    [Fact]
    public void A_fixture_whose_exporter_has_another_hash_than_its_signature_is_reported()
    {
        var before = Registrations.Mismatched.Disposals;

        var thrown = Fails(typeof(Registrations.Mismatched));

        Assert.Equal(before + 1, Registrations.Mismatched.Disposals);

        var hash = RegisteredContract.Read(typeof(IMismatched)).Model.Hash;
        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Registrations+Mismatched.Fixture (Mismatched.Fixture): it threw " +
            "System.InvalidOperationException as its screen was opened: Its exporter has hash 0000000000000001, and " +
            $"the signature its registration records has hash {hash:x16}.",
            thrown.Message);
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
    }

    // Its stream's close starts async void work that throws, which ends the test loop in the screen's close: the view
    // model is still disposed, once.
    [Fact]
    public void A_fixture_whose_stream_sends_no_value_is_reported()
    {
        var before = Registrations.Silent.Disposals;

        var thrown = Fails(typeof(Registrations.Silent));

        Assert.Equal(before + 1, Registrations.Silent.Disposals);

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Registrations+Silent.Fixture (Silent.Fixture): its stream 0, " +
            "Count, sent no value when it was subscribed.",
            thrown.Message);
    }

    [Fact]
    public void An_update_queued_by_Subscribe_cannot_stand_in_for_the_replay()
    {
        var thrown = Fails(typeof(QueuedCount.Missing));

        Assert.Contains("its stream 0, Count, sent no value when it was subscribed", thrown.Message);
    }

    [Fact]
    public void An_update_queued_after_the_replay_leaves_the_initial_value_in_the_catalog()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture([typeof(QueuedCount.Immediate)], output);

        // The replay is 1 (zigzag 2). The queued update is 42.
        Assert.Equal("""[{"number":0,"value":"Ag=="}]""", Streams(output));
    }

    // A keyed list that is not Oahu's own can replay a key twice, rows out of order, or rows with no clear before
    // them. A test screen refuses each, and the fixture fails in its words, which name the stream.
    [Fact]
    public void A_fixture_whose_keyed_list_replays_what_a_test_screen_refuses_is_reported()
    {
        var thrown = Fails(typeof(Replays.Refused));

        Assert.Equal(
            Header(3) +
            "AdamE.Oahu.Testing.Tests.Replays+Refused.Key_twice (BoardViewModel.Key_twice): stream 3, Cards: the batch " +
            "is not valid at the operation at position 2, where the list has 1 rows: the row at index 0 already has the " +
            "key of the row it inserts. None of it is applied.\n" +
            "AdamE.Oahu.Testing.Tests.Replays+Refused.No_clear (BoardViewModel.No_clear): stream 3, Cards: the batch is " +
            "not valid at the operation at position 0, where the list has 0 rows: a replay starts with a clear. None of " +
            "it is applied.\n" +
            "AdamE.Oahu.Testing.Tests.Replays+Refused.Out_of_order (BoardViewModel.Out_of_order): stream 3, Cards: the " +
            "batch is not valid at the operation at position 2, where the list has 1 rows: a replay is a clear, then an " +
            "insert of each row at the end. None of it is applied.",
            thrown.Message);
    }

    // The same list replaying a clear, then an insert of each row at the end, is captured as it replayed.
    [Fact]
    public void A_keyed_list_that_is_not_Oahus_own_and_replays_what_a_test_screen_takes_is_captured()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture([typeof(Replays.Taken)], output);

        Assert.Equal(
            $$"""[{"number":0,"value":"AA=="},{"number":1,"value":"AA=="},{"number":3,"value":"{{Base64(Batch(("a", "A"), ("b", "B")))}}"}]""",
            Streams(output));
    }

    // A fixture whose return type's assembly is missing: its signature cannot be read, and its ID, given, is still
    // checked against the others'. One with an attribute of that assembly cannot have its attributes read. The other
    // fixture of their type is checked too.
    [Fact]
    public void A_fixture_whose_signature_cannot_be_read_is_reported_and_the_others_are_checked()
    {
        using var output = new MemoryStream();

        var thrown = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Capture(FixturesOfAMissingContract(), output));

        var lines = thrown.Message.Split('\n');
        Assert.Equal(Header(3).TrimEnd('\n'), lines[0]);
        Assert.StartsWith(
            "Missing.Previews.Fixtures.Gone (missing): its signature could not be read: " +
            "System.IO.FileNotFoundException: Could not load file or assembly 'Missing.Contracts",
            lines[1]);
        Assert.EndsWith("; its ID is also the ID of Missing.Previews.Fixtures.Hidden.", lines[1]);
        Assert.Equal(
            "Missing.Previews.Fixtures.Hidden (missing): it is not public; its ID is also the ID of " +
            "Missing.Previews.Fixtures.Gone.",
            lines[2]);
        Assert.StartsWith(
            "Missing.Previews.Fixtures.Marked (no ID): its attributes could not be read, so it may be a fixture: " +
            "System.IO.FileNotFoundException: Could not load file or assembly 'Missing.Contracts",
            lines[3]);
        var inner = Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.All(inner.InnerExceptions, exception => Assert.IsType<FileNotFoundException>(exception));
        Assert.Equal(2, inner.InnerExceptions.Count);
        Assert.Equal(0, output.Length);
    }

    // A fixture that fails for another reason still takes part in the check of IDs, and neither of the pair runs.
    [Fact]
    public void A_fixture_with_another_problem_is_also_reported_for_its_ID()
    {
        DuplicatesWithProblems.Calls = 0;

        var thrown = Fails(typeof(DuplicatesWithProblems));

        Assert.Equal(
            Header(2) +
            "AdamE.Oahu.Testing.Tests.DuplicatesWithProblems.Hidden (again): it is not public; its ID is also the ID " +
            "of AdamE.Oahu.Testing.Tests.DuplicatesWithProblems.Shown.\n" +
            "AdamE.Oahu.Testing.Tests.DuplicatesWithProblems.Shown (again): its ID is also the ID of " +
            "AdamE.Oahu.Testing.Tests.DuplicatesWithProblems.Hidden.",
            thrown.Message);
        Assert.Equal(0, DuplicatesWithProblems.Calls);
    }

    [Fact]
    public void A_capture_on_a_thread_that_has_a_loop_is_refused_before_any_fixture_runs()
    {
        using var loop = new OahuTestLoop();
        using var output = new MemoryStream();
        Duplicates.Calls = 0;

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            OahuPreviews.Capture([typeof(Duplicates), typeof(Throws), typeof(ReturnsNull)], output));

        Assert.Equal(
            "Previews cannot be captured on this thread, because it already has an Oahu loop or is creating one. " +
            "Capture them on a thread that has no loop.",
            thrown.Message);
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal(0, output.Length);
    }

    // The view model's disposal awaits, and the code after the await resumes on the loop, in the capture's run.
    [Fact]
    public void Code_after_an_await_in_the_view_models_disposal_resumes_on_the_loop()
    {
        using var output = new MemoryStream();
        AsyncDisposal.SavedOn = null;

        OahuPreviews.Capture([typeof(AsyncDisposal)], output);

        Assert.Equal(Environment.CurrentManagedThreadId, AsyncDisposal.SavedOn);
    }

    // Each fixture mounts a child and shows its ID. Every capture is the same bytes, every fixture's ID is the same,
    // and it is above the IDs the native registries issue, which start below 2^62.
    [Fact]
    public void Mount_IDs_are_the_same_in_every_capture_and_name_no_native_screen()
    {
        using var first = new MemoryStream();
        using var second = new MemoryStream();
        Mounting.Ids.Clear();

        OahuPreviews.Capture([typeof(Mounting)], first);
        using (var between = new OahuTestLoop())
        {
            between.Mount<IChild>(new Child()).Dispose();
            between.Finish();
        }

        OahuPreviews.Capture([typeof(Mounting)], second);

        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.Equal(4, Mounting.Ids.Count);
        Assert.Single(Mounting.Ids.Distinct());
        Assert.True(Mounting.Ids[0] > 1L << 62);
    }

    // The fixture takes a scope, alone or with the loop in either order, and adds resources to it. The screen owns
    // the scope: it closes it last, and the scope disposes the view model first and once, and then its resources,
    // newest first, a child's mount among them. What is captured is what a fixture without a scope gives.
    [Theory]
    [InlineData(typeof(Scoped.ScopeAlone), "view model after its screen|last|first")]
    [InlineData(typeof(Scoped.LoopThenScope), "view model after its screen|last|child|first")]
    [InlineData(typeof(Scoped.ScopeThenLoop), "view model after its screen|last|child|first")]
    public void A_fixtures_scope_is_closed_with_its_screen(Type fixtures, string closed)
    {
        using var output = new MemoryStream();
        using var unscoped = new MemoryStream();
        Scoped.Log.Clear();

        OahuPreviews.Capture([fixtures], output);

        Assert.Equal(closed, string.Join('|', Scoped.Log));
        OahuPreviews.Capture([typeof(Counts)], unscoped);
        Assert.Equal(Streams(unscoped), Streams(output));
    }

    // The fixture throws with a resource in its scope, which no screen owns: the capture closes it.
    [Fact]
    public void The_scope_of_a_fixture_that_throws_is_closed()
    {
        Scoped.Log.Clear();

        var thrown = Fails(typeof(Scoped.Throws));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Scoped+Throws.Broken (CounterViewModel.Broken): it threw " +
            "System.InvalidOperationException as it was called: The fixture broke.",
            thrown.Message);
        Assert.Same(Throws.Thrown, thrown.InnerException);
        Assert.Equal(["resource"], Scoped.Log);
    }

    [Fact]
    public void The_scope_of_a_fixture_that_returns_null_is_closed()
    {
        Scoped.Log.Clear();

        var thrown = Fails(typeof(Scoped.ReturnsNull));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Scoped+ReturnsNull.Nothing (CounterViewModel.Nothing): it returned null.",
            thrown.Message);
        Assert.Null(thrown.InnerException);
        Assert.Equal(["resource"], Scoped.Log);
    }

    // The fixture returns its view model, and the work it posted throws as its run ends, which ends the test loop.
    // No screen exists yet: the capture closes the scope, which disposes the view model first.
    [Fact]
    public void The_scope_of_a_fixture_whose_posted_work_throws_is_closed()
    {
        Scoped.Log.Clear();

        var thrown = Fails(typeof(Scoped.FailsLater));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Scoped+FailsLater.Throws_later (CounterViewModel.Throws_later): it " +
            "threw System.InvalidOperationException as it was called: The work broke.",
            thrown.Message);
        Assert.Equal(["view model", "resource"], Scoped.Log);
    }

    // The exporter is refused before a screen is created, with the test loop still running: the capture closes the
    // scope inside a run, and the view model is disposed once, by the scope.
    [Fact]
    public void The_scope_of_a_fixture_whose_exporter_is_refused_is_closed()
    {
        Scoped.Log.Clear();

        var thrown = Fails(typeof(Registrations.MismatchedScoped));

        Assert.StartsWith(
            Header(1) + "AdamE.Oahu.Testing.Tests.Registrations+MismatchedScoped.Fixture (Mismatched.Fixture): it " +
            "threw System.InvalidOperationException as its screen was opened: Its exporter has hash 0000000000000001,",
            thrown.Message);
        Assert.Equal(["view model", "resource"], Scoped.Log);
    }

    // The fault ends the test loop with the screen open. The screen owns the scope by then, and its close closes it:
    // the view model is disposed once, and not again by the capture.
    [Fact]
    public void The_scope_of_a_fixture_whose_screen_faults_the_loop_is_closed_once()
    {
        var before = Unreadable.Disposals;
        Scoped.Log.Clear();

        var thrown = Fails(typeof(Scoped.Faults));

        Assert.StartsWith(
            Header(1) + "AdamE.Oahu.Testing.Tests.Scoped+Faults.Unreadable (CounterViewModel.Unreadable): it threw " +
            "AdamE.Oahu.OahuFaultException as its screen was opened:",
            thrown.Message);
        Assert.Equal(before + 1, Unreadable.Disposals);
        Assert.Equal(["resource"], Scoped.Log);
    }

    // A resource of the scope throws as the screen closes it. The view model and the scope's other resource are
    // still disposed, and the fixture fails, as it does for what its own screen throws.
    [Fact]
    public void A_fixture_whose_scope_throws_as_it_closes_is_reported()
    {
        Scoped.Log.Clear();

        var thrown = Fails(typeof(Scoped.ClosesBadly));

        Assert.Equal(
            Header(1) + "AdamE.Oahu.Testing.Tests.Scoped+ClosesBadly.Closes_badly (CounterViewModel.Closes_badly): " +
            "the loop reported a failure: a method or a close threw, or a task failed. " +
            "System.AggregateException: Closing the hosted screen failed. (The child broke.).",
            thrown.Message);
        Assert.IsType<AggregateException>(thrown.InnerException);
        Assert.Equal(["view model", "resource"], Scoped.Log);
    }

    // A day is its days since 1970-01-01 and a time of day its ticks since midnight, each as a zigzag varint; bytes
    // are their length, then themselves, so 100 KB of them are a message of their own like any other.
    [Fact]
    public void A_day_a_time_of_day_and_bytes_are_captured_as_their_wire_bytes()
    {
        using var output = new MemoryStream();

        OahuPreviews.Capture([typeof(Schedules)], output);

        var hash = RegisteredContract.Read(typeof(IScheduleViewModel)).Model.Hash.ToString("x16", null);
        var day = Base64([0x8c, 0xb5, 0x02]);
        var time = Base64([0x80, 0x88, 0xc6, 0x85, 0xb1, 0x13]);
        var attachment = Base64([0xa0, 0x8d, 0x06, .. Schedules.Attachment.AsSpan()]);
        Assert.Equal(
            $$"""{"version":1,"previews":[{"id":"ScheduleViewModel.Leap_day","title":"Leap day","name":"Leap_day","source":"AdamE.Oahu.Testing.Tests.Schedules.Leap_day","contract":{"name":"AdamE.Oahu.Testing.Previews.IScheduleViewModel","assembly":"AdamE.Oahu.Testing.Previews","hash":"{{hash}}"},"streams":[{"number":0,"value":"{{day}}"},{"number":1,"value":"{{time}}"},{"number":2,"value":"{{attachment}}"}]}]}""" + "\n",
            Encoding.UTF8.GetString(output.ToArray()));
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

    // A fixtures assembly with a type whose method returns an interface of an assembly that is not there, and a
    // private one of the same ID. It is loaded in a context of its own, and the contracts' assembly never is.
    private static Assembly FixturesOfAMissingContract()
    {
        var contracts = new PersistedAssemblyBuilder(new AssemblyName("Missing.Contracts"), typeof(object).Assembly);
        var contractsModule = contracts.DefineDynamicModule("Missing.Contracts");
        var gone = contractsModule
            .DefineType("Missing.IGone", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        gone.CreateType();
        var goneAttribute = contractsModule
            .DefineType("Missing.GoneAttribute", TypeAttributes.Public | TypeAttributes.Sealed, typeof(Attribute));
        var goneConstructor = goneAttribute.DefineDefaultConstructor(MethodAttributes.Public);
        goneAttribute.CreateType();

        var fixtures = new PersistedAssemblyBuilder(new AssemblyName("Missing.Previews"), typeof(object).Assembly);
        var type = fixtures.DefineDynamicModule("Missing.Previews").DefineType(
            "Missing.Previews.Fixtures", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var preview = new CustomAttributeBuilder(typeof(OahuPreviewAttribute).GetConstructor([typeof(string)])!, ["missing"]);
        foreach (var (name, attributes, returns) in new[]
                 {
                     ("Gone", MethodAttributes.Public, (Type)gone),
                     ("Hidden", MethodAttributes.Private, typeof(ICounterViewModel)),
                 })
        {
            var method = type.DefineMethod(name, attributes | MethodAttributes.Static, returns, Type.EmptyTypes);
            method.SetCustomAttribute(preview);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
        }

        // A fixture with another attribute, of a type in the missing assembly, so its attributes cannot be read.
        var marked = type.DefineMethod("Marked", MethodAttributes.Public | MethodAttributes.Static,
            typeof(ICounterViewModel), Type.EmptyTypes);
        marked.SetCustomAttribute(new CustomAttributeBuilder(typeof(OahuPreviewAttribute).GetConstructor([typeof(string)])!, ["marked"]));
        marked.SetCustomAttribute(new CustomAttributeBuilder(goneConstructor, []));
        var markedIl = marked.GetILGenerator();
        markedIl.Emit(OpCodes.Ldnull);
        markedIl.Emit(OpCodes.Ret);

        type.CreateType();
        using var bytes = new MemoryStream();
        fixtures.Save(bytes);
        bytes.Position = 0;
        return new AssemblyLoadContext("Missing.Previews", isCollectible: true).LoadFromStream(bytes);
    }

    // The streams of a capture's one preview, as they are written.
    private static string Streams(MemoryStream capture)
    {
        using var json = JsonDocument.Parse(capture.ToArray());
        return json.RootElement.GetProperty("previews")[0].GetProperty("streams").GetRawText();
    }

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

internal sealed class Unreadable : ICounterViewModel, IDisposable
{
    public static int Disposals { get; private set; }

    public IOahuState<int> Count => throw new InvalidOperationException("The count cannot be read.");

    public void Dispose() => Disposals++;
}

// Starts work that throws after its first await, posted to the context it started on, as async void work does.
internal static class Later
{
    public static void Throw(string message) => Run(message);

    private static async void Run(string message)
    {
        await Task.Yield();
        throw new InvalidOperationException(message);
    }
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

internal static class WrongParameters
{
    public static int Calls { get; private set; }

    [OahuPreview]
    public static ICounterViewModel A_scope_and_a_number(OahuScope scope, int number) => new Counter(Calls++);

    [OahuPreview]
    public static ICounterViewModel A_scope_by_reference(ref OahuScope scope) => new Counter(Calls++);

    [OahuPreview]
    public static ICounterViewModel Two_loops(OahuTestLoop first, OahuTestLoop second) => new Counter(Calls++);

    [OahuPreview]
    public static ICounterViewModel Two_scopes(OahuScope first, OahuScope second) => new Counter(Calls++);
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

    // The view model waits on a task that its disposal completes, so the code after the await runs in the disposal's
    // run; and it waits on one that never completes, which is left waiting.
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

internal sealed class QueuedCount(bool replay) : ICounterViewModel, IOahuState<int>
{
    public IOahuState<int> Count => this;

    public int Current => 1;

    public IDisposable Subscribe(IObserver<int> observer)
    {
        if (replay)
            observer.OnNext(Current);
        var events = new EventSource<int>();
        var subscription = events.Subscribe(observer);
        events.Publish(42);
        return subscription;
    }

    internal static class Missing
    {
        [OahuPreview]
        public static ICounterViewModel Fixture() => new QueuedCount(false);
    }

    internal static class Immediate
    {
        [OahuPreview]
        public static ICounterViewModel Fixture() => new QueuedCount(true);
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


internal static class Posts
{
    public static int Disposals { get; private set; }

    public static bool ClosedBeforeDisposal { get; private set; }

    [OahuPreview]
    public static ICounterViewModel Throws_later() => new Starts();

    // A view model whose state starts async void work that throws as it is subscribed, and counts its observers. Its
    // disposal starts such work too.
    private sealed class Starts : ICounterViewModel, IDisposable, IOahuState<int>
    {
        private int _observers;

        public IOahuState<int> Count => this;

        public int Current => 5;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observers++;
            observer.OnNext(Current);
            Later.Throw("The work broke.");
            return new Owned(() => _observers--);
        }

        public void Dispose()
        {
            Disposals++;
            ClosedBeforeDisposal = _observers == 0;
            Later.Throw("The disposal broke.");
        }
    }
}

internal static class EmptyId
{
    [OahuPreview("")]
    public static ICounterViewModel Blank() => new Counter(0);
}

internal static class DuplicatesWithProblems
{
    public static int Calls { get; set; }

    [OahuPreview("again")]
    public static ICounterViewModel Shown()
    {
        Calls++;
        return new Counter(1);
    }

    [OahuPreview("again")]
    private static ICounterViewModel Hidden()
    {
        Calls++;
        return new Counter(2);
    }
}

internal static class AsyncDisposal
{
    // The thread the code after the disposal's await ran on.
    public static int? SavedOn { get; set; }

    [OahuPreview]
    public static ICounterViewModel Saves()
    {
        Counter? model = null;
        model = new Counter(1, () => _ = Save(model!));
        return model;
    }

    private static async Task Save(Counter model)
    {
        await Task.Yield();
        model.Count.Set(2);
        SavedOn = Environment.CurrentManagedThreadId;
    }
}

internal static class Mounting
{
    // The mount ID each fixture's view model showed, in each capture.
    public static List<long> Ids { get; } = [];

    [OahuPreview]
    public static ICounterViewModel First(OahuTestLoop loop) => Mounted(loop);

    [OahuPreview]
    public static ICounterViewModel Second(OahuTestLoop loop) => Mounted(loop);

    // The ID's low bits are the count, so the capture holds it.
    private static Counter Mounted(OahuTestLoop loop)
    {
        var mount = loop.Mount<IChild>(new Child());
        Ids.Add(mount.Id);
        return new Counter(unchecked((int)mount.Id), mount.Dispose);
    }
}

/// <summary>Contracts whose registrations are written by hand, each wrong in one way, and a fixture of each.</summary>
internal static class Registrations
{
    [OahuPreview]
    public static ITwice Twice() => null!;

    internal static class Unreadable
    {
        [OahuPreview]
        public static IUnreadable Fixture() => null!;
    }

    internal static class Garbled
    {
        [OahuPreview]
        public static IGarbled Fixture() => null!;
    }

    internal static class Mismatched
    {
        public static int Disposals { get; private set; }

        // Its disposal starts work that throws.
        [OahuPreview]
        public static IMismatched Fixture() => new Stub(() =>
        {
            Disposals++;
            Later.Throw("The disposal broke.");
        });
    }

    internal static class MismatchedScoped
    {
        [OahuPreview]
        public static IMismatched Fixture(OahuScope scope)
        {
            scope.Add(Scoped.Logs("resource"));
            return new Stub(() => Scoped.Log.Add("view model"));
        }
    }

    internal static class Silent
    {
        public static int Disposals { get; private set; }

        // Its stream's close starts work that throws, as SilentRegistrationAttribute makes it.
        [OahuPreview]
        public static ISilent Fixture() => new Stub(() => Disposals++);
    }

    private sealed class Stub(Action disposing) : IMismatched, ISilent, IDisposable
    {
        public void Dispose() => disposing();
    }
}

/// <summary>Fixtures of a board whose keyed list is not Oahu's own, and replays the operations it is given.</summary>
internal static class Replays
{
    internal static class Refused
    {
        [OahuPreview]
        public static IBoardViewModel Key_twice() => Board(new ListOp<CardRow>.Clear(), Insert(0, "a"), Insert(1, "a"));

        [OahuPreview]
        public static IBoardViewModel No_clear() => Board(Insert(0, "a"), Insert(1, "b"));

        [OahuPreview]
        public static IBoardViewModel Out_of_order() => Board(new ListOp<CardRow>.Clear(), Insert(0, "a"), Insert(0, "b"));
    }

    internal static class Taken
    {
        [OahuPreview]
        public static IBoardViewModel Two_rows() => Board(new ListOp<CardRow>.Clear(), Insert(0, "a"), Insert(1, "b"));
    }

    private static BoardViewModel Board(params ListOp<CardRow>[] replay) => new(new Replayed(replay));

    // A row whose title is its key in upper case.
    private static ListOp<CardRow> Insert(int index, string key) =>
        new ListOp<CardRow>.Insert(index, new CardRow(key, key.ToUpperInvariant()));

    private sealed class Replayed(ListOp<CardRow>[] replay) : IOahuKeyedList<CardRow>
    {
        public IReadOnlyList<CardRow> Items => [];

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<CardRow>>> observer)
        {
            observer.OnNext(replay);
            return new Owned();
        }
    }
}

internal interface ITwice;

internal interface IUnreadable;

internal interface IGarbled;

internal interface IMismatched;

internal interface ISilent;

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class TwiceFirstRegistrationAttribute : OahuExporterRegistrationAttribute<ITwice>
{
    public override OahuExporter CreateExporter(ITwice viewModel) => throw new NotSupportedException();
}

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class TwiceSecondRegistrationAttribute : OahuExporterRegistrationAttribute<ITwice>
{
    public override OahuExporter CreateExporter(ITwice viewModel) => throw new NotSupportedException();
}

/// <summary>A registration whose constructor throws, so it cannot be read.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class UnreadableRegistrationAttribute : OahuExporterRegistrationAttribute<IUnreadable>
{
    public UnreadableRegistrationAttribute() => throw Thrown;

    public static InvalidOperationException Thrown { get; } = new("The registration cannot be made.");

    public override OahuExporter CreateExporter(IUnreadable viewModel) => throw new NotSupportedException();
}

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class GarbledRegistrationAttribute : OahuExporterRegistrationAttribute<IGarbled>
{
    public override OahuExporter CreateExporter(IGarbled viewModel) => throw new NotSupportedException();
}

/// <summary>A registration whose exporter has hash 1, which is not its signature's.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class MismatchedRegistrationAttribute : OahuExporterRegistrationAttribute<IMismatched>
{
    public override OahuExporter CreateExporter(IMismatched viewModel) => new SilentExporter("Mismatched", 1);
}

/// <summary>A registration whose exporter has its signature's hash, and sends nothing when a stream opens.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class SilentRegistrationAttribute : OahuExporterRegistrationAttribute<ISilent>
{
    public override OahuExporter CreateExporter(ISilent viewModel) =>
        new SilentExporter("Silent", RegisteredContract.Read(typeof(ISilent)).Model.Hash,
            () => Later.Throw("The stream's close broke."));
}

/// <summary>An exporter that opens each stream and sends nothing on it, and calls closing as one closes.</summary>
internal sealed class SilentExporter(string nativeName, ulong hash, Action? closing = null) : OahuExporter(nativeName, hash)
{
    protected override IDisposable? OpenStream(int stream) => new Owned(closing);

    protected override void CallMember(int member, ReadOnlySpan<byte> argument)
    {
    }
}

internal static class Schedules
{
    // 100,000 bytes, whose length is the count a0 8d 06.
    internal static readonly OahuBytes Attachment = OahuBytes.Create([.. Enumerable.Range(0, 100_000).Select(at => (byte)(at * 13))]);

    [OahuPreview]
    public static IScheduleViewModel Leap_day() => new Schedule();

    private sealed class Schedule : IScheduleViewModel
    {
        public IOahuState<DateOnly> Day { get; } = new StateSource<DateOnly>(new DateOnly(2024, 2, 29));

        public IOahuState<TimeOnly> Time { get; } = new StateSource<TimeOnly>(new TimeOnly(9, 15));

        public IOahuState<OahuBytes> Attachment { get; } = new StateSource<OahuBytes>(Schedules.Attachment);
    }
}

/// <summary>Fixtures that take a scope, and what each scope's close disposed, in order.</summary>
internal static class Scoped
{
    public static List<string> Log { get; } = [];

    public static Owned Logs(string name) => new(() => Log.Add(name));

    // A view model of the count Counts shows, with two resources in its scope, and between them a child's mount when
    // the fixture has the loop to mount one.
    private static Shelf Composed(OahuScope scope, OahuTestLoop? loop)
    {
        scope.Add(Logs("first"));
        if (loop is not null)
            scope.Add(loop.Mount<IChild>(new Child(), Logs("child")));
        scope.Add(Logs("last"));
        return new Shelf();
    }

    internal static class ScopeAlone
    {
        [OahuPreview]
        public static ICounterViewModel Composed(OahuScope scope) => Scoped.Composed(scope, null);
    }

    internal static class LoopThenScope
    {
        [OahuPreview]
        public static ICounterViewModel Composed(OahuTestLoop loop, OahuScope scope) => Scoped.Composed(scope, loop);
    }

    internal static class ScopeThenLoop
    {
        [OahuPreview]
        public static ICounterViewModel Composed(OahuScope scope, OahuTestLoop loop) => Scoped.Composed(scope, loop);
    }

    internal static class Throws
    {
        [OahuPreview]
        public static ICounterViewModel Broken(OahuScope scope)
        {
            scope.Add(Logs("resource"));
            throw Tests.Throws.Thrown;
        }
    }

    internal static class ReturnsNull
    {
        [OahuPreview]
        public static ICounterViewModel Nothing(OahuScope scope)
        {
            scope.Add(Logs("resource"));
            return null!;
        }
    }

    internal static class FailsLater
    {
        [OahuPreview]
        public static ICounterViewModel Throws_later(OahuScope scope)
        {
            scope.Add(Logs("resource"));
            Later.Throw("The work broke.");
            return new Counter(1, () => Log.Add("view model"));
        }
    }

    internal static class Faults
    {
        [OahuPreview]
        public static ICounterViewModel Unreadable(OahuScope scope)
        {
            scope.Add(Logs("resource"));
            return new Unreadable();
        }
    }

    internal static class ClosesBadly
    {
        [OahuPreview]
        public static ICounterViewModel Closes_badly(OahuScope scope)
        {
            scope.Add(Logs("resource"));
            scope.Add(new Owned(() => throw new InvalidOperationException("The child broke.")));
            return new Counter(1, () => Log.Add("view model"));
        }
    }

    // A view model whose state counts its observers, so its disposal can tell whether the screen still observes it.
    private sealed class Shelf : ICounterViewModel, IDisposable, IOahuState<int>
    {
        private int _observers;

        public IOahuState<int> Count => this;

        public int Current => 5;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observers++;
            observer.OnNext(Current);
            return new Owned(() => _observers--);
        }

        public void Dispose() => Log.Add(_observers == 0 ? "view model after its screen" : "view model before its screen");
    }
}
