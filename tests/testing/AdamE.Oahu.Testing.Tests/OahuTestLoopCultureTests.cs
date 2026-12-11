using System.Globalization;
using System.Runtime.ExceptionServices;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// The test's culture and UI culture are the test's own, and reading them can throw. What the test loop throws must
/// still be what it says it throws, and its message must still be readable under them. The runtime reads the UI
/// culture to look up the text of its own messages, and the culture to write a number or a date.
/// </summary>
/// <remarks>
/// Each test runs on a thread of its own, which it leaves with no test loop even when an assertion fails.
/// </remarks>
public sealed class OahuTestLoopCultureTests
{
    private const string UICulture = "UI culture";
    private const string Culture = "culture";

    [Theory]
    [InlineData("Run(Action)", "action")]
    [InlineData("Run(Func<Task>)", "asyncCode")]
    public void A_null_argument_to_Run_throws_ArgumentNullException_when_the_UI_culture_name_cannot_be_read(
        string run, string parameter) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            var thrown = Under(UICulture, () =>
            {
                if (run == "Run(Action)")
                    test.Run((Action)null!);
                else
                    test.Run((Func<Task>)null!);
            });

            // An argument exception adds its parameter's name to Message from the runtime's text as Message is read,
            // so Message is read here, with the test's UI culture restored.
            var refused = Assert.IsType<ArgumentNullException>(thrown);
            Assert.Equal(parameter, refused.ParamName);
            var runtimes = Assert.IsType<ArgumentNullException>(
                Record.Exception(() => ArgumentNullException.ThrowIfNull((object?)null, parameter)));
            Assert.Equal(runtimes.Message, refused.Message);

            // The refusal ended nothing.
            var ran = false;
            test.Run(() => ran = true);
            Assert.True(ran);
            test.Finish();
        });

    [Fact]
    public void A_RunTimeout_of_zero_throws_ArgumentOutOfRangeException_when_the_UI_culture_name_cannot_be_read() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            var thrown = Under(UICulture, () => test.RunTimeout = TimeSpan.Zero);

            var refused = Assert.IsType<ArgumentOutOfRangeException>(thrown);
            Assert.Equal("value", refused.ParamName);
            Assert.Equal(TimeSpan.Zero, refused.ActualValue);
            var runtimes = Assert.IsType<ArgumentOutOfRangeException>(Record.Exception(() =>
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(TimeSpan.Zero, TimeSpan.Zero, "value")));
            Assert.Equal(runtimes.Message, refused.Message);
            Assert.Equal(TimeSpan.FromSeconds(10), test.RunTimeout);
            test.Finish();
        });

    // The issue's case is a second Finish. A run checks the end the same way.
    [Theory]
    [InlineData("Finish")]
    [InlineData("RunPosted")]
    public void A_finished_test_loop_says_it_is_over_in_a_message_that_reads_under_an_unreadable_UI_culture(
        string call) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop();
            test.Finish();

            string? message = null;
            var thrown = Under(UICulture, () =>
            {
                try
                {
                    if (call == "Finish")
                        test.Finish();
                    else
                        test.RunPosted();
                }
                catch (ObjectDisposedException over)
                {
                    message = over.Message;
                    throw;
                }
            });

            Assert.IsType<ObjectDisposedException>(thrown);
            Assert.Equal(
                "The test loop is over. Posted work threw, a run timed out, a run threw this loop's first-fault " +
                "diagnostic, or the loop was finished or disposed.",
                message);
        });

    // The runtime makes the exception for a task cancelled without one, with a message from its own text. Whatever
    // the culture throws then, even a cancellation, is not the task's.
    [Theory]
    [InlineData(nameof(FormatException))]
    [InlineData(nameof(OperationCanceledException))]
    [InlineData(nameof(InvalidOperationException))]
    public void A_task_cancelled_without_an_exception_throws_TaskCanceledException_when_the_UI_culture_name_throws(
        string kind) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var reads = new List<Exception>();
            var culture = new UnreadableUICulture(() =>
            {
                Exception read = kind switch
                {
                    nameof(FormatException) => new FormatException("The UI culture's name was read."),
                    nameof(OperationCanceledException) => new OperationCanceledException("The UI culture's name was read."),
                    _ => new InvalidOperationException("The UI culture's name was read."),
                };
                reads.Add(read);
                return read;
            });

            string? message = null;
            var thrown = Under(culture, () =>
            {
                try
                {
                    test.Run(() => Task.FromCanceled(new CancellationToken(canceled: true)));
                }
                catch (TaskCanceledException cancelled)
                {
                    message = cancelled.Message;
                    throw;
                }
            });

            var cancelled = Assert.IsType<TaskCanceledException>(thrown);
            Assert.Equal("A task was canceled.", message);
            Assert.Same(reads[0], cancelled.InnerException);
            test.Finish();
        });

    // As on main: the runtime's own exception, which names the task and its token.
    [Fact]
    public void A_task_cancelled_without_an_exception_throws_the_runtimes_TaskCanceledException_under_a_readable_culture() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            using var source = new CancellationTokenSource();
            source.Cancel();
            var canceled = Task.FromCanceled(source.Token);

            var thrown = Record.Exception(() => test.Run(() => canceled));

            var cancelled = Assert.IsType<TaskCanceledException>(thrown);
            Assert.Same(canceled, cancelled.Task);
            Assert.Equal(source.Token, cancelled.CancellationToken);
            Assert.Null(cancelled.InnerException);
            test.Finish();
        });

    [Fact]
    public void A_task_cancelled_by_an_exception_throws_that_exception_when_the_UI_culture_name_cannot_be_read() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var cancellation = new OperationCanceledException("Load was cancelled.");

            var thrown = Under(UICulture, () => test.Run(async () =>
            {
                await Task.Yield();
                throw cancellation;
            }));

            Assert.Same(cancellation, thrown);
            test.Finish();
        });

    // A time span is written with no culture.
    [Theory]
    [InlineData(UICulture)]
    [InlineData(Culture)]
    public void A_run_that_times_out_names_its_RunTimeout_when_the_culture_cannot_be_read(string culture) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
            var pending = new TaskCompletionSource();

            string? message = null;
            var thrown = Under(culture, () =>
            {
                try
                {
                    test.Run(() => pending.Task);
                }
                catch (TimeoutException timedOut)
                {
                    message = timedOut.Message;
                    throw;
                }
            });

            Assert.IsType<TimeoutException>(thrown);
            Assert.Equal("The test loop's run lasted longer than its RunTimeout of 00:00:00.0500000.", message);
            test.Dispose();
            pending.SetResult();
        });

    // Runs action with the culture or UI culture made unreadable, and returns what it threw, unread.
    private static Exception? Under(string culture, Action action) =>
        culture == UICulture ? Under(new UnreadableUICulture(), action) : Under(new UnreadableCulture(), action);

    // Runs action with an unreadable UI culture or culture installed, and returns what it threw, unread.
    private static Exception? Under(CultureInfo culture, Action action)
    {
        var previousUICulture = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        if (culture is UnreadableUICulture)
            CultureInfo.CurrentUICulture = culture;
        else
            CultureInfo.CurrentCulture = culture;
        try
        {
            action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUICulture;
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static void OnItsOwnThread(Action body)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        });
        thread.Start();
        thread.Join();
        if (thrown is not null)
            ExceptionDispatchInfo.Throw(thrown);
    }
}
