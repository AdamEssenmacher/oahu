using System.Reflection;
using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using Xunit;
using Xunit.v3;

namespace AdamE.Oahu.Hosting
{
    /// <summary>
    /// Stands in for hosting code in the tests of <see cref="Tests.Loop.RuleFaults"/>: the check goes by the namespace
    /// of the code that threw.
    /// </summary>
    internal static class RuleFaultStandIn
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowsAnotherType() => throw new InvalidOperationException("A rule, as another type.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowsThroughTheRuntime() => ObjectDisposedException.ThrowIf(true, typeof(RuleFaultStandIn));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowsOahusType() => throw new OahuFaultException("A rule, as Oahu's type.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Calls(Action called) => called();
    }
}

namespace AdamE.Oahu.Tests.Loop
{
    public sealed class RuleFaultCheckTests
    {
        [Fact]
        public void A_fault_of_another_type_that_hosting_code_threw_is_found()
        {
            var found = RuleFaults.Describe(Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!);

            Assert.Equal(
                "System.InvalidOperationException thrown by AdamE.Oahu.Hosting.RuleFaultStandIn.ThrowsAnotherType: " +
                "A rule, as another type.",
                found);
        }

        [Fact]
        public void One_that_hosting_code_threw_through_a_helper_of_the_runtime_is_found()
        {
            var thrown = Record.Exception(RuleFaultStandIn.ThrowsThroughTheRuntime)!;

            Assert.IsType<ObjectDisposedException>(thrown);
            Assert.StartsWith(
                "System.ObjectDisposedException thrown by AdamE.Oahu.Hosting.RuleFaultStandIn.ThrowsThroughTheRuntime:",
                RuleFaults.Describe(thrown));
        }

        [Fact]
        public void A_fault_of_Oahus_own_type_is_not()
        {
            Assert.Null(RuleFaults.Describe(Record.Exception(RuleFaultStandIn.ThrowsOahusType)!));
        }

        [Fact]
        public void What_code_that_hosting_code_called_threw_is_not()
        {
            var thrown = Record.Exception(() => RuleFaultStandIn.Calls(ThrowsAsAnAppWould))!;

            Assert.Null(RuleFaults.Describe(thrown));
        }

        [Fact]
        public void A_fault_that_was_never_thrown_is_not_judged()
        {
            Assert.Null(RuleFaults.Describe(new InvalidOperationException("Raised by a test, not thrown.")));
        }

        [Fact]
        public void The_recording_sink_records_what_it_finds_for_the_test_that_raised_it()
        {
            var sink = new RecordingFaultSink();
            var id = TestContext.Current.Test!.UniqueID;

            sink.HandleFatalFault(Record.Exception(RuleFaultStandIn.ThrowsOahusType)!);
            Assert.Empty(RuleFaults.Take(id));

            sink.HandleFatalFault(Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!);
            Assert.Single(RuleFaults.Take(id));
            Assert.Empty(RuleFaults.Take(id));
        }

        [Fact]
        public void The_recording_sink_checks_a_fault_before_it_reads_the_faults_trace()
        {
            // Reading the trace makes its text, which reads the UI culture: here that throws, after the check.
            var sink = new RecordingFaultSink();
            var id = TestContext.Current.Test!.UniqueID;
            var fault = Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!;

            var thrown = UnnamedCulture.Run(() => sink.HandleFatalFault(fault));

            Assert.Equal("The culture's name was read.", Assert.IsType<InvalidOperationException>(thrown).Message);
            Assert.Single(RuleFaults.Take(id));
            Assert.Same(fault, Assert.Single(sink.Faults));
        }

        [Fact]
        public void A_fault_raised_on_a_thread_that_carries_no_test_is_recorded_for_the_test_that_made_the_sink()
        {
            var sink = new RecordingFaultSink();
            var id = TestContext.Current.Test!.UniqueID;
            var wrong = Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!;

            // A thread started while the flow of the execution context is suppressed carries no test. A fault raised
            // there must not be left where the next test to end, whichever it is, would take it.
            var carried = "not read";
            using (ExecutionContext.SuppressFlow())
            {
                var worker = new Thread(() =>
                {
                    carried = TestContext.Current.Test?.UniqueID;
                    sink.HandleFatalFault(wrong);
                });
                worker.Start();
                worker.Join();
            }

            Assert.Null(carried);
            Assert.Empty(RuleFaults.Take("another test"));
            Assert.Single(RuleFaults.Take(id));
        }

        [Fact]
        public void The_check_records_for_the_test_it_is_given_and_not_for_the_test_of_the_thread_that_calls_it()
        {
            var wrong = Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!;

            RuleFaults.Check(wrong, "the test that made the sink");

            Assert.Empty(RuleFaults.Take(TestContext.Current.Test!.UniqueID));
            Assert.Single(RuleFaults.Take("the test that made the sink"));
        }

        [Fact]
        public void A_test_in_which_one_was_found_fails_when_it_ends()
        {
            var after = new RuleFaultsAreOahusAttribute();
            var test = (IXunitTest)TestContext.Current.Test!;
            var method = typeof(RuleFaultCheckTests).GetMethod(nameof(A_test_in_which_one_was_found_fails_when_it_ends))!;

            // Nothing found: the test is left alone.
            after.After(method, test);

            new RecordingFaultSink().HandleFatalFault(Record.Exception(RuleFaultStandIn.ThrowsAnotherType)!);
            var failure = Record.Exception(() => after.After(method, test));

            Assert.NotNull(failure);
            Assert.Contains("RuleFaultStandIn.ThrowsAnotherType", failure.Message, StringComparison.Ordinal);

            // It was taken, so this test's own end finds nothing.
            Assert.Empty(RuleFaults.Take(test.UniqueID));
        }

        [Fact]
        public void The_check_runs_at_the_end_of_every_test_of_the_assembly()
        {
            // That xUnit runs an assembly's attribute around each test is shown by the mutations of the change that
            // added the check: a rule put back to its old type fails the test that breaks the rule, by this alone.
            Assert.Single(typeof(RuleFaults).Assembly.GetCustomAttributes<RuleFaultsAreOahusAttribute>());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowsAsAnAppWould() => throw new InvalidOperationException("The app's own.");
    }
}
