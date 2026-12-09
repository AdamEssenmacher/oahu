using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using AdamE.Oahu.Tests.Sources;
using Xunit;
using Xunit.v3;

namespace AdamE.Oahu.Tests.Loop;

public sealed class CultureReadCheckTests
{
    private const string App = "the app's";
    private const string Oahu = "Oahu's";
    private const string PassedOver = "passed over";

    private static readonly Assembly s_tests = typeof(CultureReadCheckTests).Assembly;

    private static readonly Func<object, string> s_toString =
        typeof(object).GetMethod(nameof(ToString))!.CreateDelegate<Func<object, string>>();

    private static readonly Expression<Func<int, string>> s_compiled =
        static value => value.ToString(CultureInfo.CurrentCulture).Trim();

    private static readonly Func<Hides, string> s_hidesToString =
        typeof(Hides).GetMethod(nameof(ToString), BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)!
            .CreateDelegate<Func<Hides, string>>();

    private static readonly Lazy<Func<int, string>> s_emitted = new(Emitted);

    private static readonly MethodInfo s_convertToString =
        typeof(Convert).GetMethod(nameof(Convert.ToString), [typeof(int)])!;

    private static readonly MethodInfo s_formats =
        typeof(CultureReadCheckTests).GetMethod(nameof(Formats), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo s_stack =
        typeof(CultureReadCheckTests).GetMethod(nameof(Stack), BindingFlags.Static | BindingFlags.NonPublic)!;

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
        // The lambda ends in a later call than the read, so it is a frame when the read is made.
        var text = OahuState.Derive(source, static value => value.ToString(CultureInfo.CurrentCulture).Trim());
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

    [Theory]
    [InlineData("a method of the tests", App, "its module is in the tests' assembly")]
    [InlineData("a lambda of the tests", App, "the compiler puts it in a class of the tests' assembly")]
    [InlineData(
        "a method of the tests in a namespace named as the runtime's are",
        App,
        "its module is in the tests' assembly, whatever its namespace is called")]
    [InlineData("a method of the runtime's", PassedOver, "its module is in an assembly of the runtime's folder")]
    [InlineData("a compiled expression", App, "it has no type, and its module is in an assembly made as the app runs")]
    [InlineData(
        "a method of an assembly emitted while the tests run",
        App,
        "its assembly is made as the app runs, with a type, and has no file")]
    [InlineData("a dynamic method owned by no type", App, "its module is in an assembly made as the app runs")]
    [InlineData("a dynamic method owned by a type of the tests", App, "it has no type, and its module is the tests'")]
    [InlineData("a dynamic method owned by a type of Oahu's", Oahu, "it has no type, and its module is Oahu's")]
    [InlineData(
        "a method of the runtime's called through reflection",
        PassedOver,
        "the method called, the runtime's reflection and the method it makes for the call are all in its modules")]
    [InlineData(
        "a method of the tests called through reflection",
        App,
        "the method called is nearer the read than the runtime's reflection, and its module is the tests'")]
    [InlineData("an override of ToString", PassedOver, "it answers ToString")]
    [InlineData("a method named ToString that overrides nothing", App, "it does not answer object's ToString")]
    [InlineData("an override of Equals", App, "of object's methods only ToString asks for a value's text")]
    [InlineData("a record", PassedOver, "the compiler wrote its member writer and its ToString")]
    [InlineData("a record struct", PassedOver, "the compiler wrote its member writer and its ToString")]
    [InlineData(
        "a record whose author wrote the member writer",
        PassedOver,
        "the compiler wrote the ToString of the record the member writer is in")]
    [InlineData(
        "a record struct whose author wrote the member writer",
        PassedOver,
        "the compiler wrote the ToString of the record the member writer is in")]
    [InlineData(
        "a record whose author wrote the member writer and a generic ToString",
        PassedOver,
        "the compiler wrote the ToString that takes no type, which is the one the record's text is asked of")]
    [InlineData(
        "a record whose author wrote ToString",
        PassedOver,
        "the compiler wrote the member writer, and the author's ToString is an override")]
    [InlineData(
        "a method of the member writer's name in a record, taking something else",
        App,
        "a member writer takes the builder, so this is a method of the tests like any other")]
    [InlineData(
        "a method of the member writer's name and parameter in a class that is no record",
        App,
        "the compiler wrote neither it nor the ToString of its class")]
    [InlineData(
        "a method of the member writer's name and parameter in a class with a generic ToString too",
        App,
        "the compiler wrote neither it nor either ToString of its class")]
    [InlineData(
        "a generic static method of the member writer's name and parameter in a record, given as the callback",
        App,
        "the compiler's member writer is an instance method with no type parameters")]
    [InlineData(
        "a generic method of the member writer's name and parameter in a record, given as the callback",
        App,
        "the compiler's member writer has no type parameters")]
    [InlineData(
        "a static method of the member writer's name and parameter, given as the callback",
        App,
        "the compiler wrote neither it nor a ToString of its class")]
    public void Each_kind_of_frame_is_whose_the_model_says(string frame, string whose, string why)
    {
        // Oahu's derived state calls the frame, and the frame formats a negative number with the thread's culture. So
        // the frame is the nearest to the read that is not plainly the runtime's, and Oahu's own is the next one out.
        var text = frame switch
        {
            "a method of the tests" => Derived(-1, Formats),
            "a lambda of the tests" => Derived(-1, static value => value.ToString(CultureInfo.CurrentCulture).Trim()),
            "a method of the tests in a namespace named as the runtime's are" =>
                Derived(-1, Systematic.App.Formats.WithTheCultureOfTheThread),
            "a method of the runtime's" => Derived(-1, (Func<int, string>)Convert.ToString),
            "a compiled expression" => Derived(-1, s_compiled.Compile()),
            "a method of an assembly emitted while the tests run" => Derived(-1, s_emitted.Value),
            "a dynamic method owned by no type" => Derived(-1, Generated(owner: null)),
            "a dynamic method owned by a type of the tests" => Derived(-1, Generated(typeof(CultureReadCheckTests))),
            "a dynamic method owned by a type of Oahu's" => Derived(-1, Generated(typeof(OahuState))),
            "a method of the runtime's called through reflection" => CalledThroughReflection(s_convertToString),
            "a method of the tests called through reflection" => CalledThroughReflection(s_formats),
            "an override of ToString" => Printed(new Minus()),
            "a method named ToString that overrides nothing" => Derived(new Hides(), s_hidesToString),
            "an override of Equals" => Compared(),
            "a record" => Printed(new Written(-1)),
            "a record struct" => Printed(new WrittenStruct(-1)),
            "a record whose author wrote the member writer" => Printed(new WriterByHand(-1)),
            "a record struct whose author wrote the member writer" => Printed(new WriterByHandStruct(-1)),
            "a record whose author wrote the member writer and a generic ToString" =>
                Printed(new WriterByHandWithGenericText(-1)),
            "a record whose author wrote ToString" => Printed(new TextByHand(-1)),
            "a method of the member writer's name in a record, taking something else" => Printed(new Helped(-1)),
            "a method of the member writer's name and parameter in a class that is no record" =>
                Printed(new NoRecord(-1)),
            "a method of the member writer's name and parameter in a class with a generic ToString too" =>
                Printed(new NoRecordWithGenericText(-1)),
            "a generic static method of the member writer's name and parameter in a record, given as the callback" =>
                Derived(new StringBuilder(), WrittenWithAGenericWriter.PrintMembers<int>),
            "a generic method of the member writer's name and parameter in a record, given as the callback" =>
                Derived(new StringBuilder(), new WrittenWithAGenericWriterOfItsOwn(-1).PrintMembers<int>),
            "a static method of the member writer's name and parameter, given as the callback" =>
                Derived(new StringBuilder(), PrintMembers),
            _ => throw new ArgumentException($"No frame is known as {frame}.", nameof(frame)),
        };
        Assert.Contains("-1", text, StringComparison.Ordinal);

        var found = CultureReads.Take(TestContext.Current.Test!.UniqueID)
            .Where(static read => read.EndsWith(" read the culture's number format", StringComparison.Ordinal))
            .ToArray();
        var says = $"{frame} is {whose}: {why}";
        switch (whose)
        {
            case App:
                // It decides, and it is not Oahu's.
                Assert.True(found.Length == 0, $"{says}. Found: {string.Join("; ", found)}");
                break;
            case PassedOver:
                // The next frame out decides, and that is the derived state's, which called it. It is not named
                // here: the lambda that calls the callback ends in that call, and compiled with a tail call it is no
                // frame, so the method of the derived state that called the lambda is found in its place.
                Assert.True(
                    found is [var read] &&
                        read.StartsWith("AdamE.Oahu.", StringComparison.Ordinal) &&
                        !read.StartsWith("AdamE.Oahu.Tests.", StringComparison.Ordinal),
                    $"{says}. Found: {string.Join("; ", found)}");
                break;
            case Oahu:
                // It decides, and it is found by its own name.
                Assert.True(
                    found is ["Formats, a method with no type in AdamE.Oahu, read the culture's number format"],
                    $"{says}. Found: {string.Join("; ", found)}");
                break;
            default:
                Assert.Fail($"No frame is {whose}.");
                break;
        }
    }

    [Fact]
    public void The_method_the_runtime_makes_for_a_call_through_reflection_is_the_runtimes()
    {
        // The row of the table above passes whether or not the runtime made a method for the call: it calls a method
        // through its own code the first times. So this looks at the frame itself. Each stack starts at the caller of
        // the method called, and the tests' assembly stands in for Oahu's.
        StackTrace? made = null;
        for (var call = 0; call < 16 && made is null; call++)
        {
            var stack = CallsThroughReflection();
            if (stack.GetFrame(0)?.GetMethod() is { DeclaringType: null })
                made = stack;
        }

        Assert.NotNull(made);
        Assert.Same(typeof(object).Assembly, made.GetFrame(0)!.GetMethod()!.Module.Assembly);
        Assert.Equal(
            "AdamE.Oahu.Tests.Loop.CultureReadCheckTests.CallsThroughReflection",
            CultureReads.Reader(made, s_tests));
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

        // Once, and as what was read: a number formatted is a read of the number format and not of a format besides.
        Assert.Same(before, CultureInfo.CurrentCulture);
        Assert.Equal([$"AdamE.Oahu.Tests.Loop.CultureReadCheckTests.Read read the culture's {what}"], found);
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
    public void A_read_made_after_its_test_ended_is_kept_for_the_end_of_the_run()
    {
        // The tests' own assembly stands in for Oahu's, and a test that does not exist for one that has ended.
        const string ended = "a test that has ended";
        var before = CultureInfo.CurrentCulture;
        CultureReads.Watch(ended, s_tests);
        var outlived = CultureInfo.CurrentCulture;
        Assert.Empty(CultureReads.Unwatch(ended));

        // A thread that outlived the test still carries its culture. Twice: a late read is kept once.
        CultureInfo.CurrentCulture = outlived;
        try
        {
            Assert.Equal("-1", Formats(-1));
            Assert.Equal("-1", Formats(-1));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        Assert.Empty(CultureReads.Take(ended));
        var late = CultureReads.TakeLate(ended);
        Assert.All(
            late,
            static read => Assert.EndsWith(
                ", for the test a test that has ended, which had ended",
                read,
                StringComparison.Ordinal));
        Assert.Single(
            late,
            static read => read.StartsWith(
                "AdamE.Oahu.Tests.Loop.CultureReadCheckTests.Formats read the culture's number format,",
                StringComparison.Ordinal));
        Assert.Empty(CultureReads.TakeLate(ended));
    }

    [Fact]
    public void A_read_made_as_the_test_takes_its_reads_is_taken_then_or_later()
    {
        // A test that does not exist stands in for the one being run. Another thread records reads, each of its own,
        // while this one takes them as they come. What is tested is the gate between recording and taking, so the
        // reads are recorded as Oahu's without the stack walk that tells whose a read is, which other tests cover.
        //
        // Without the gate, a read is lost only when its thread is held up between finding where the test's reads
        // are kept and adding to it, just as the take removes what is kept: a moment, so the reads are taken many
        // times. Both threads pause between their turns, outside the gate, since a gate need not be fair: a thread
        // that takes it again at once can keep the other from it for most of a second. The reader stops once the takes
        // are done, and waits whenever it is far ahead of the last take that found reads, so that neither a taker that
        // is not run for a while nor takes that find nothing leave it recording reads by the million.
        //
        // The takes go on until there have been a number of them, or for a time, as the next test's wait does. A slow
        // machine takes fewer in that time, and catches a lost read less often, so fewer are needed: the test needs a
        // smaller number of takes that found reads, to show that it raced at all, and goes on past the time until it
        // has them. That is bounded only by a guard against a hang, so that if the reads are never taken the reader is
        // still stopped. The guard is not a speed the test needs: a run that passes has stopped long before it.
        //
        // The reads are numbered, and each take's are marked off by number and then let go, so that what the test
        // holds stays small however many reads a slow taker leaves the reader to record.
        const string test = "a test that takes its reads as they are made";
        const int takesWanted = 300_000;
        const int takesNeeded = 1_000;
        var taken = new NumberedReads();
        var takes = 0;
        var recorded = 0;
        var before = CultureInfo.CurrentCulture;
        CultureReads.Watch(test, s_tests);
        try
        {
            var taking = new StrongBox<int>();
            using var stop = new ManualResetEventSlim();
            var reader = new Thread(() => recorded = RecordsReadsAheadOfTakes(test, stop, taking));
            reader.Start();
            try
            {
                var waited = Stopwatch.StartNew();
                while (takes < takesWanted &&
                    (waited.Elapsed < ReadWait || (takes < takesNeeded && waited.Elapsed < TakesHangGuard)))
                {
                    var some = CultureReads.Take(test);
                    if (some.Count > 0)
                        Volatile.Write(ref taking.Value, ++takes);
                    taken.MarkOff(some);
                    Thread.SpinWait(PauseBetweenTakes);
                }
            }
            finally
            {
                // Stopped however the takes end, so that a take that throws does not leave the reader recording.
                stop.Set();
                reader.Join();
            }
        }
        finally
        {
            taken.MarkOff(CultureReads.Unwatch(test));
            CultureInfo.CurrentCulture = before;
        }

        Assert.True(
            takes >= takesNeeded,
            $"Reads were taken {takes} time(s) while they were recorded, of at least {takesNeeded}, when the guard " +
            $"against a hang ran out at {TakesHangGuard.TotalSeconds:F0} s: the reader recorded {recorded} read(s). " +
            "The takes stalled: a run that passes reaches the number long before.");
        Assert.True(
            taken.Unnumbered == 0,
            $"{taken.Unnumbered} read(s) taken were not numbered, the first \"{taken.FirstUnnumbered}\": the test counts " +
            "only the reads its reader numbers.");
        Assert.Equal(recorded, taken.Count);
    }

    [Fact]
    public void A_read_made_as_its_test_ends_is_the_tests_or_late()
    {
        // As above, and the test ends while the reads are recorded: each read is taken during the test, taken at its
        // end, or kept as late. The end is a moment, so the test ends many times. The reader goes on until it is told
        // the test has ended, and records a few reads more, so each end comes while reads are being recorded. Until a
        // take has found reads, the reader records only a number of them, and then waits outside the gate, so that
        // the reads it holds stay bounded if none is ever taken, and so that the taker gets the gate.
        //
        // Each signal is set by one thread and seen by the other, and proves what happened before it:
        // - waiting, set by the reader: it has recorded its number of reads, and each of those records has returned.
        //   A take that begins after the taker sees it must find them, so one that then finds nothing fails the test,
        //   at the first assertion.
        // - firstTaken, set by the taker: a take has found reads. The reader records again from then on, and pauses
        //   outside the gate between its records, as the take test's reader does, so that the end gets the gate.
        // - recordedSinceTheTake, set by the reader: a record that it began after it saw firstTaken has returned, so it
        //   is recording again. A record begun before firstTaken does not count, even one that returns after it. The
        //   test ends only once this is set, or fails at the second assertion, so each end races a read.
        // - ended, set by the taker: the end has returned, or the test failed. Each record that the reader begins
        //   after it sees this comes after the end, and is kept as late: the third and fourth assertions.
        // - The join: every record has returned, and the reader's count includes each one: the last assertion.
        const string test = "a test that ends as its reads are made";
        const int ends = 200;
        const int readsAfterTheEnd = 10;
        const string afterTheEnd = ", for the test " + test + ", which had ended";
        var before = CultureInfo.CurrentCulture;
        for (var end = 0; end < ends; end++)
        {
            var taken = new HashSet<string>(StringComparer.Ordinal);
            using var ended = new ManualResetEventSlim();
            using var firstTaken = new ManualResetEventSlim();
            using var waiting = new ManualResetEventSlim();
            using var recordedSinceTheTake = new ManualResetEventSlim();
            var recorded = 0;
            CultureReads.Watch(test, s_tests);
            CultureInfo.CurrentCulture = before;
            var reader = new Thread(
                () => recorded = RecordsReadsUntil(
                    test, ended, readsAfterTheEnd, firstTaken, waiting, recordedSinceTheTake));
            reader.Start();

            // The test ends once a read is taken, and the reader stops once the test has ended. The wait for that
            // first read is bounded, so that if no read is ever taken the reader is still stopped, and the test fails
            // here rather than runs until the runner is killed.
            var firstReadTaken = false;
            var nothingLeftToTake = false;
            var recordedAgain = false;
            var unwatched = false;
            IReadOnlyList<string> late;
            try
            {
                var waited = Stopwatch.StartNew();
                while (taken.Count == 0 && waited.Elapsed < ReadWait)
                {
                    var readerWaits = waiting.IsSet;
                    taken.UnionWith(CultureReads.Take(test));
                    if (readerWaits && taken.Count == 0)
                    {
                        nothingLeftToTake = true;
                        break;
                    }

                    Thread.Yield();
                }

                // The wait for a record begun after the take has a bound of its own.
                firstReadTaken = taken.Count > 0;
                if (firstReadTaken)
                {
                    firstTaken.Set();
                    recordedAgain = recordedSinceTheTake.Wait(ReadWait, TestContext.Current.CancellationToken);
                }

                taken.UnionWith(CultureReads.Unwatch(test));
                unwatched = true;
            }
            finally
            {
                // Stopped however the test ends, as above, and its late reads taken, so that a take or an end that
                // throws does not leave them for the end of the run, which would fail the run for reads of Oahu's.
                // They are taken first: the reader has stopped, and an end that threw may throw again.
                ended.Set();
                reader.Join();
                late = CultureReads.TakeLate(test);
                if (!unwatched)
                    CultureReads.Unwatch(test);
            }

            Assert.True(
                firstReadTaken,
                nothingLeftToTake
                    ? $"The first read was never taken: at end {end + 1} of {ends}, the reader had recorded its " +
                        "reads and was waiting, and a take begun after that found none."
                    : $"The first read was never taken: at end {end + 1} of {ends}, the reader recorded {recorded} " +
                        $"read(s) and none was taken, in {ReadWait.TotalSeconds:F0} s.");
            Assert.True(
                recordedAgain,
                $"The reader recorded no read after the first take: at end {end + 1} of {ends}, in " +
                $"{ReadWait.TotalSeconds:F0} s, so the test ended without racing a read.");
            Assert.True(late.Count >= readsAfterTheEnd, $"{late.Count} read(s) were kept as late.");
            Assert.All(late, static read => Assert.EndsWith(afterTheEnd, read, StringComparison.Ordinal));
            taken.UnionWith(late.Select(static read => read[..^afterTheEnd.Length]));
            Assert.Equal(recorded, taken.Count);
        }
    }

    [Fact]
    public void The_run_fails_at_its_end_when_a_read_was_late()
    {
        LateCultureReads.End([]);

        const string late = "Oahu's method read the culture's number format, for the test 1, which had ended";
        var failure = Record.Exception(() => LateCultureReads.End([late]));

        Assert.NotNull(failure);
        Assert.Contains(late, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_check_runs_at_the_end_of_every_test_of_the_assembly()
    {
        // That xUnit runs an assembly's attribute around each test is shown by the tests above, which find themselves
        // watched, and by the change that added the check: with the check alone, the tests that reached a read of
        // Oahu's failed, and none of them was written for it.
        Assert.Single(s_tests.GetCustomAttributes<OahuReadsNoCultureAttribute>());

        // And the reads made after a test ended are failed at the end of the run.
        Assert.Single(
            s_tests.GetCustomAttributes<AssemblyFixtureAttribute>(),
            static fixture => fixture.AssemblyFixtureType == typeof(LateCultureReads));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Prints(object value) => $"The value is {value}.";

    // How long the race tests wait for the reads they take. A read is recorded at once.
    private static readonly TimeSpan ReadWait = TimeSpan.FromSeconds(10);

    // How long the take test may go on for the takes it needs, measured, as ReadWait is, from the start of the takes,
    // so it ends 50 s past ReadWait: a guard against a hang, not a speed the test needs. A shared runner has made fewer
    // than a hundred a second, and a run stops once it has them.
    private static readonly TimeSpan TakesHangGuard = TimeSpan.FromSeconds(60);

    // Records reads numbered from 0, each of its own, for the test, until it is told to stop, then some more. Until
    // it is told that a take has found reads, it records only a number of them, and then says it waits, and waits,
    // outside the gate, to be told that or to stop. Once a record that it began after it was told has returned, it
    // says so, and from then on it pauses outside the gate between its records. Returns how many it recorded.
    private static int RecordsReadsUntil(
        string test,
        ManualResetEventSlim stop,
        int more,
        ManualResetEventSlim taken,
        ManualResetEventSlim waiting,
        ManualResetEventSlim recordedSinceTheTake)
    {
        const int readsBeforeATake = 10_000;
        var read = 0;
        while (!stop.IsSet)
        {
            if (read >= readsBeforeATake && !taken.IsSet)
            {
                waiting.Set();
                var spin = new SpinWait();
                while (!taken.IsSet && !stop.IsSet)
                    spin.SpinOnce();

                continue;
            }

            var afterTheTake = taken.IsSet;
            CultureReads.Record($"read {read++}", test);
            if (afterTheTake)
            {
                if (!recordedSinceTheTake.IsSet)
                    recordedSinceTheTake.Set();
                Thread.SpinWait(PauseBetweenReads);
            }
        }

        for (var last = read + more; read < last; read++)
            CultureReads.Record($"read {read}", test);

        return read;
    }

    // How long each of the take test's threads pauses between its turns, outside the gate. The taker's pause lets the
    // reader in. The reader's is shorter: it leaves the gate free for a take that waits, and a reader that is quicker
    // between reads gives a take that races it more reads to race.
    private const int PauseBetweenTakes = 20;
    private const int PauseBetweenReads = 4;

    // The reads the take test has taken, read 0, read 1 and so on, marked off by number: a bit for each, where a set of
    // the reads themselves would hold every one of them until the test ends. Count is the number of different reads
    // marked off. A read that is not numbered is counted, and the first one kept, to fail the test and name it.
    private sealed class NumberedReads
    {
        private const string Prefix = "read ";
        private System.Collections.BitArray _marked = new(1 << 16);

        public int Count { get; private set; }

        public int Unnumbered { get; private set; }

        public string? FirstUnnumbered { get; private set; }

        public void MarkOff(IReadOnlyList<string> reads)
        {
            foreach (var read in reads)
            {
                if (!read.StartsWith(Prefix, StringComparison.Ordinal) ||
                    !int.TryParse(read.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    FirstUnnumbered ??= read;
                    Unnumbered++;
                    continue;
                }

                if (number >= _marked.Length)
                    _marked.Length = Math.Max(number + 1, _marked.Length * 2);
                if (!_marked[number])
                {
                    _marked[number] = true;
                    Count++;
                }
            }
        }
    }

    // Records reads numbered from 0, each of its own, for the test, until it is told to stop, with a pause between
    // them. Once it has recorded a number of reads since it last saw a take that found reads, it waits for the next.
    // Returns how many it recorded.
    private static int RecordsReadsAheadOfTakes(string test, ManualResetEventSlim stop, StrongBox<int> taking)
    {
        const int readsAhead = 1_000;
        var read = 0;
        var seen = 0;
        var since = 0;
        while (!stop.IsSet)
        {
            var spin = new SpinWait();
            while (since >= readsAhead && Volatile.Read(ref taking.Value) == seen && !stop.IsSet)
                spin.SpinOnce();

            if (Volatile.Read(ref taking.Value) is var now && now != seen)
            {
                seen = now;
                since = 0;
            }

            CultureReads.Record($"read {read++}", test);
            since++;
            Thread.SpinWait(PauseBetweenReads);
        }

        return read;
    }

    // Oahu calls the callback itself: no frame of the tests is between the derived state's and the callback's.
    private static string Derived<T>(T value, Func<T, string> callback)
    {
        using var host = new LoopHarness();
        return OahuState.Derive(new StateSource<T>(value), callback).Current;
    }

    // Oahu calls the value's ToString itself. The delegate is object's ToString, which C# cannot write as a method
    // group for a parameter, so the override is the callback.
    private static string Printed(object value) => Derived(value, s_toString);

    // Oahu compares the value it is given with the one it holds, through the runtime's comparer.
    private static string Compared()
    {
        using var host = new LoopHarness();
        var asked = new StrongBox<string>("It was not compared.");
        var source = new StateSource<Weighed>(new Weighed(asked));
        source.Set(new Weighed(asked));
        return asked.Value!;
    }

    // Oahu calls the runtime's reflection itself, which calls the method. More than once, so that the runtime has
    // made a method for the call if it makes one.
    private static string CalledThroughReflection(MethodInfo method)
    {
        using var host = new LoopHarness();
        var value = new StateSource<object?>(null);
        var arguments = new StateSource<object?[]?>([1]);
        var text = OahuState.Derive(value, arguments, method.Invoke);
        for (var argument = 2; argument < 8; argument++)
        {
            Assert.NotNull(text.Current);
            arguments.Set([argument]);
        }

        arguments.Set([-1]);
        return (string)text.Current!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StackTrace CallsThroughReflection() => (StackTrace)s_stack.Invoke(null, null)!;

    // The stack from the caller of this method outwards.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StackTrace Stack() => new(skipFrames: 1, fNeedFileInfo: false);

    // The number is formatted before the method's last call, here and in the other frames of the table that decide:
    // a method that ended in the call that reads the culture could be left with a tail call, and be no frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Formats(int value) => value.ToString(CultureInfo.CurrentCulture).Trim();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string PrintMembers(StringBuilder builder) =>
        builder.Append((-1).ToString(CultureInfo.CurrentCulture)).ToString();

    // A method made as the app runs, which formats its argument with the thread's culture.
    // A method of an assembly made while the tests run, as a mocking library makes one: its assembly has no file.
    private static Func<int, string> Emitted()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Emitted"), AssemblyBuilderAccess.Run);
        var type = assembly.DefineDynamicModule("Emitted")
            .DefineType("Formats", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var method = type.DefineMethod(
            "WithTheCultureOfTheThread", MethodAttributes.Public | MethodAttributes.Static, typeof(string), [typeof(int)]);
        var code = method.GetILGenerator();
        code.Emit(OpCodes.Ldarga_S, (byte)0);
        code.Emit(OpCodes.Call, typeof(int).GetMethod(nameof(ToString), Type.EmptyTypes)!);
        code.Emit(OpCodes.Callvirt, typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes)!);
        code.Emit(OpCodes.Ret);
        return type.CreateType().GetMethod(method.Name)!.CreateDelegate<Func<int, string>>();
    }

    private static Func<int, string> Generated(Type? owner)
    {
        var method = owner is null
            ? new DynamicMethod("Formats", typeof(string), [typeof(int)])
            : new DynamicMethod("Formats", typeof(string), [typeof(int)], owner, skipVisibility: true);
        var code = method.GetILGenerator();
        code.Emit(OpCodes.Ldarga_S, (byte)0);
        code.Emit(OpCodes.Call, typeof(int).GetMethod(nameof(ToString), Type.EmptyTypes)!);
        code.Emit(OpCodes.Callvirt, typeof(string).GetMethod(nameof(string.Trim), Type.EmptyTypes)!);
        code.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<int, string>>();
    }

    private static void Read(string what)
    {
        var culture = CultureInfo.CurrentCulture;
        switch (what)
        {
            case "number format":
                Assert.Equal("-1", (-1).ToString(culture));
                break;
            case "format":
                // Formatting with a provider asks it for a formatter of its own, which a culture does not have.
                Assert.Equal("a", string.Format(culture, "{0}", "a"));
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

    private sealed class Minus
    {
        public override string ToString() => (-1).ToString(CultureInfo.CurrentCulture).Trim();
    }

    private sealed class Hides
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public new string ToString() => (-1).ToString(CultureInfo.CurrentCulture).Trim();
    }

    private sealed class Weighed(StrongBox<string> asked)
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override bool Equals(object? obj)
        {
            asked.Value = (-1).ToString(CultureInfo.CurrentCulture);
            return ReferenceEquals(this, obj);
        }

        public override int GetHashCode() => 0;
    }

    private record Written(int Value);

    // Records whose compiler wrote their member writer and ToString, each with a generic method of the writer's name
    // and parameter: one static, and one of the record's own.
    private sealed record WrittenWithAGenericWriter(int Value)
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string PrintMembers<T>(StringBuilder builder) =>
            builder.Append((-1).ToString(CultureInfo.CurrentCulture)).Append(typeof(T).Name).ToString();
    }

    private sealed record WrittenWithAGenericWriterOfItsOwn(int Value)
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public string PrintMembers<T>(StringBuilder builder) =>
            builder.Append(Value.ToString(CultureInfo.CurrentCulture)).Append(typeof(T).Name).ToString();
    }

    private readonly record struct WrittenStruct(int Value);

    private record WriterByHand(int Value)
    {
        protected virtual bool PrintMembers(StringBuilder builder)
        {
            builder.Append(Value.ToString(CultureInfo.CurrentCulture));
            return true;
        }
    }

    private readonly record struct WriterByHandStruct(int Value)
    {
        private bool PrintMembers(StringBuilder builder)
        {
            builder.Append(Value.ToString(CultureInfo.CurrentCulture));
            return true;
        }
    }

    private sealed record TextByHand(int Value)
    {
        public override string ToString()
        {
            var text = new StringBuilder();
            PrintMembers(text);
            return text.ToString();
        }
    }

    // A record whose member writer has a helper of its own name.
    private sealed record Helped(int Value)
    {
        private bool PrintMembers(StringBuilder builder)
        {
            builder.Append(PrintMembers(Value));
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string PrintMembers(int value) => value.ToString(CultureInfo.CurrentCulture).Trim();
    }

    private sealed class NoRecord(int value)
    {
        public override string ToString()
        {
            var text = new StringBuilder();
            PrintMembers(text);
            return text.ToString();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool PrintMembers(StringBuilder builder)
        {
            builder.Append(value.ToString(CultureInfo.CurrentCulture));
            return builder.Length > 0;
        }
    }

    // A record whose member writer is its author's, beside a ToString that takes a type and no value.
    private sealed record WriterByHandWithGenericText(int Value)
    {
        public string ToString<T>() => $"{typeof(T).Name} {Value}";

        private bool PrintMembers(StringBuilder builder)
        {
            builder.Append(Value.ToString(CultureInfo.CurrentCulture));
            return true;
        }
    }

    // NoRecord, beside a ToString that takes a type and no value.
    private sealed class NoRecordWithGenericText(int value)
    {
        public override string ToString()
        {
            var text = new StringBuilder();
            PrintMembers(text);
            return text.ToString();
        }

        public string ToString<T>() => $"{typeof(T).Name} {value}";

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool PrintMembers(StringBuilder builder)
        {
            builder.Append(value.ToString(CultureInfo.CurrentCulture));
            return builder.Length > 0;
        }
    }
}
