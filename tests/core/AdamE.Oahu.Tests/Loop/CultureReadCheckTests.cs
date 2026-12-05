using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Tests.Sources;
using Xunit;
using Xunit.v3;

namespace AdamE.Oahu.Tests.Loop;

public sealed class CultureReadCheckTests
{
    private static readonly Assembly s_tests = typeof(CultureReadCheckTests).Assembly;

    [Fact]
    public void A_read_that_Oahus_code_asked_the_runtime_for_is_found()
    {
        using var host = new LoopHarness();
        var id = TestContext.Current.Test!.UniqueID;
        var source = new StateSource<int>(-1);

        // The function is the runtime's own, so the code that asked the runtime to format the number is the derived
        // state's: a negative number is formatted with the sign of the thread's culture.
        var text = OahuState.Derive(source, (Func<int, string>)Convert.ToString);
        Assert.Equal("-1", text.Current);

        var found = CultureReads.Take(id);
        Assert.Contains(
            found,
            read => read.StartsWith("AdamE.Oahu.", StringComparison.Ordinal) &&
                read.EndsWith(" read the culture's number format", StringComparison.Ordinal));

        // It was taken, so this test's own end finds nothing.
        Assert.Empty(CultureReads.Take(id));
    }

    [Fact]
    public void A_read_by_the_test_or_by_code_of_the_apps_that_Oahu_called_is_not()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(-1);

        Assert.Equal("-1", (-1).ToString(CultureInfo.CurrentCulture));
        var text = OahuState.Derive(source, static value => value.ToString(CultureInfo.CurrentCulture));
        Assert.Equal("-1", text.Current);

        Assert.Empty(CultureReads.Take(TestContext.Current.Test!.UniqueID));
    }

    [Fact]
    public void A_read_made_to_answer_ToString_belongs_to_whoever_called_it()
    {
        OahuList<double> list = [-1.5];
        var id = TestContext.Current.Test!.UniqueID;

        // Printed by the test: the list writes its item with the item's own ToString, in the caller's culture.
        Assert.Equal("[-1.5]", list.ToString());
        Assert.Equal("The list is [-1.5].", $"The list is {list}.");
        Assert.Empty(CultureReads.Take(id));

        // Printed by Oahu into a message of its own, which the tests' assembly stands in for: found, as the read of
        // the method that asked for the text.
        CultureReads.Watch("a test that does not exist", s_tests);
        Assert.Equal("The value is [-1.5].", Prints(list));
        var found = CultureReads.Unwatch("a test that does not exist");

        Assert.Equal(
            ["AdamE.Oahu.Tests.Loop.CultureReadCheckTests.Prints read the culture's number format"],
            found.Where(static read => read.EndsWith("number format", StringComparison.Ordinal)));
        Assert.Empty(CultureReads.Take(id));
    }

    [Fact]
    public void A_record_writes_its_members_for_whoever_called_its_ToString()
    {
        // One of Oahu's own records. The compiler gives a record a method that writes its members, which ToString
        // calls: the index is formatted there, in Oahu's assembly, to answer the test.
        var removed = new ListOp<KeyedListSourceTests.Row>.Remove(-1);
        var id = TestContext.Current.Test!.UniqueID;

        Assert.Equal("Remove { Index = -1 }", removed.ToString());
        Assert.Equal("It was Remove { Index = -1 }.", $"It was {removed}.");
        Assert.Empty(CultureReads.Take(id));

        // Printed by Oahu into a message of its own, which the tests' assembly stands in for: found, as the read of
        // the method that asked for the text, and not lost at the record's own method.
        CultureReads.Watch("a test that does not exist", s_tests);
        Assert.Equal("The value is Remove { Index = -1 }.", Prints(removed));
        var found = CultureReads.Unwatch("a test that does not exist");

        Assert.Equal(
            ["AdamE.Oahu.Tests.Loop.CultureReadCheckTests.Prints read the culture's number format"],
            found.Where(static read => read.EndsWith("number format", StringComparison.Ordinal)));
        Assert.Empty(CultureReads.Take(id));
    }

    [Fact]
    public void A_method_that_only_has_the_name_of_a_records_is_judged_as_any_other()
    {
        // The tests' own assembly stands in for Oahu's. This method writes no record's members, so it is the reader.
        CultureReads.Watch("a test that does not exist", s_tests);
        Assert.Equal("-1", PrintMembers(-1));
        var found = CultureReads.Unwatch("a test that does not exist");

        Assert.Equal(
            ["AdamE.Oahu.Tests.Loop.CultureReadCheckTests.PrintMembers read the culture's number format"],
            found.Where(static read => read.EndsWith("number format", StringComparison.Ordinal)));
    }

    [Fact]
    public void Code_of_the_apps_is_the_apps_whatever_its_namespace_is_called()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(-1);

        // The namespace begins as the runtime's namespaces do. What decides is whose assembly the code is in.
        var text = OahuState.Derive(source, Systematic.App.Formats.WithTheCultureOfTheThread);
        Assert.Equal("-1", text.Current);

        Assert.Empty(CultureReads.Take(TestContext.Current.Test!.UniqueID));
    }

    [Theory]
    [InlineData("number format")]
    [InlineData("date format")]
    [InlineData("comparison")]
    [InlineData("casing")]
    [InlineData("format")]
    public void Each_thing_the_runtime_formats_compares_or_changes_case_with_is_watched(string what)
    {
        // The tests' own assembly stands in for Oahu's, and a test that does not exist for the one being run.
        var before = CultureInfo.CurrentCulture;
        CultureReads.Watch("a test that does not exist", s_tests);
        Assert.NotSame(before, CultureInfo.CurrentCulture);

        // Twice: a read is reported once, however often it is made.
        Read(what);
        Read(what);
        var found = CultureReads.Unwatch("a test that does not exist");

        Assert.Same(before, CultureInfo.CurrentCulture);
        Assert.Single(
            found,
            read => read == $"AdamE.Oahu.Tests.Loop.CultureReadCheckTests.Read read the culture's {what}");
        Assert.Empty(CultureReads.Take(TestContext.Current.Test!.UniqueID));
        Assert.Empty(CultureReads.Take("a test that does not exist"));
    }

    [Fact]
    public void The_watched_culture_answers_as_the_invariant_culture_does()
    {
        var watched = new WatchedCulture("a test that does not exist");
        var moment = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

        Assert.Equal(CultureInfo.InvariantCulture.Name, watched.Name);
        Assert.Equal((-1234.5).ToString("N1", CultureInfo.InvariantCulture), (-1234.5).ToString("N1", watched));
        Assert.Equal(moment.ToString(CultureInfo.InvariantCulture), moment.ToString(watched));
        Assert.Equal("I", "i".ToUpper(watched));

        // Read by the test, so nothing was recorded.
        Assert.Empty(CultureReads.Take("a test that does not exist"));
    }

    [Fact]
    public void A_test_runs_with_the_watched_culture_and_so_do_the_threads_it_starts()
    {
        CultureInfo? onAnotherThread = null;

        Assert.IsType<WatchedCulture>(CultureInfo.CurrentCulture);
        OtherThread.Run(() => onAnotherThread = CultureInfo.CurrentCulture);
        Assert.Same(CultureInfo.CurrentCulture, onAnotherThread);

        // The UI culture is left as it was: see the remarks of CultureReads.
        Assert.IsNotType<WatchedCulture>(CultureInfo.CurrentUICulture);
    }

    [Fact]
    public async Task A_test_that_awaits_goes_on_with_the_watched_culture()
    {
        var before = CultureInfo.CurrentCulture;
        Assert.IsType<WatchedCulture>(before);

        await Task.Yield();
        Assert.Same(before, CultureInfo.CurrentCulture);

        await Task.Run(() => Assert.Same(before, CultureInfo.CurrentCulture), TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 30_000)]
    public async Task A_test_with_a_time_limit_runs_with_the_watched_culture()
    {
        Assert.IsType<WatchedCulture>(CultureInfo.CurrentCulture);
        await Task.Delay(1, TestContext.Current.CancellationToken);
        Assert.IsType<WatchedCulture>(CultureInfo.CurrentCulture);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Each_row_of_a_theory_runs_with_the_watched_culture(int row)
    {
        Assert.True(row > 0);
        Assert.IsType<WatchedCulture>(CultureInfo.CurrentCulture);
    }

    [Fact]
    public void Unwatching_leaves_a_culture_that_was_set_since()
    {
        var before = CultureInfo.CurrentCulture;
        var set = new CultureInfo("fr-FR");
        try
        {
            CultureReads.Watch("a test that does not exist", s_tests);
            CultureInfo.CurrentCulture = set;
            CultureReads.Unwatch("a test that does not exist");

            Assert.Same(set, CultureInfo.CurrentCulture);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void A_thread_that_carries_no_test_is_not_watched()
    {
        // A thread started while the flow of the execution context is suppressed carries neither the test nor its
        // culture, so what Oahu reads there is not found.
        CultureInfo? there = null;
        using (ExecutionContext.SuppressFlow())
        {
            var worker = new Thread(() => there = CultureInfo.CurrentCulture);
            worker.Start();
            worker.Join();
        }

        Assert.NotNull(there);
        Assert.IsNotType<WatchedCulture>(there);
    }

    [Fact]
    public void A_test_in_which_Oahu_read_the_culture_fails_when_it_ends()
    {
        var after = new OahuReadsNoCultureAttribute();
        var test = (IXunitTest)TestContext.Current.Test!;
        var method = typeof(CultureReadCheckTests).GetMethod(
            nameof(A_test_in_which_Oahu_read_the_culture_fails_when_it_ends))!;

        // Nothing found: the test is left alone, and has the culture it had before it was watched.
        var watched = CultureInfo.CurrentCulture;
        after.After(method, test);
        Assert.IsNotType<WatchedCulture>(CultureInfo.CurrentCulture);

        after.Before(method, test);
        Assert.IsType<WatchedCulture>(CultureInfo.CurrentCulture);
        Assert.NotSame(watched, CultureInfo.CurrentCulture);
        using (new LoopHarness())
            _ = OahuState.Derive(new StateSource<int>(-1), (Func<int, string>)Convert.ToString).Current;

        var failure = Record.Exception(() => after.After(method, test));

        Assert.NotNull(failure);
        Assert.Contains("AdamE.Oahu.", failure.Message, StringComparison.Ordinal);
        Assert.Contains("read the culture's number format", failure.Message, StringComparison.Ordinal);

        // It was taken, so this test's own end finds nothing.
        Assert.Empty(CultureReads.Take(test.UniqueID));
    }

    [Fact]
    public void The_check_runs_at_the_end_of_every_test_of_the_assembly()
    {
        // That xUnit runs an assembly's attribute around each test is shown by the tests above, which find themselves
        // watched, and by the change that added the check: with the check alone, the tests that reached a read of
        // Oahu's failed, and none of them was written for it.
        Assert.Single(s_tests.GetCustomAttributes<OahuReadsNoCultureAttribute>());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Prints(object value) => $"The value is {value}.";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string PrintMembers(int value) => value.ToString(CultureInfo.CurrentCulture);

    private static void Read(string what)
    {
        var culture = CultureInfo.CurrentCulture;
        switch (what)
        {
            case "number format":
            case "format":
                Assert.Equal("-1", (-1).ToString(culture));
                break;
            case "date format":
                Assert.NotEmpty(DateTime.UnixEpoch.ToString(culture));
                break;
            case "comparison":
                Assert.NotEqual(0, string.Compare("a", "b", culture, CompareOptions.None));
                break;
            case "casing":
                Assert.Equal("A", "a".ToUpper(culture));
                break;
            default:
                Assert.Fail($"No read is known for {what}.");
                break;
        }
    }
}
