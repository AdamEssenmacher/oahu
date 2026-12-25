using Microsoft.Playwright;
using Xunit;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>What the host does in a browser, as the published conformance app shows it.</summary>
public sealed class ConformanceTests(ConformanceBrowser browser) : IClassFixture<ConformanceBrowser>
{
    private const string FaultType = "System.TimeZoneNotFoundException";

    // What the host writes to standard error.
    private const string FaultLine = "An Oahu fault ends the app: " + FaultType;

    [Fact]
    public async Task Every_probe_passes()
    {
        // Less than the CI job's limit, so that the job names the probe that hangs.
        await using var loaded = await browser.LoadAsync("", TimeSpan.FromMinutes(2));
        string? overall = null;
        string? errorUi = null;
        string? unanswered = null;
        try
        {
            // An app that ended never writes its overall result. A fail-fast that no JavaScript called into is no page
            // error, and only its text in the console shows it.
            while ((overall = await loaded.FindTextAsync("overall")) is null && loaded.PageErrors.Length == 0 &&
                !loaded.ConsoleTexts.Any(static text => text.Contains("An Oahu fault ended", StringComparison.Ordinal)))
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            errorUi = await loaded.ErrorUiAsync();
        }
        // Playwright's own exception is what a question gets once the browser's page has crashed.
        catch (Exception exception) when (exception is TimeoutException or PlaywrightException)
        {
            unanswered = exception.Message;
        }

        // From the console, which has them when the page no longer answers.
        var lines = ProbeLines(loaded.ConsoleLogs);
        Output(
            $"""
            {string.Join(Environment.NewLine, lines)}
            #blazor-error-ui: {errorUi}
            {loaded.Describe()}
            """);
        var failed = lines.Where(static line => !line.StartsWith("PASS ", StringComparison.Ordinal)).ToArray();
        Assert.True(failed.Length == 0, string.Join(Environment.NewLine, failed));
        Assert.True(unanswered is null, unanswered);
        Assert.Equal("PASS", overall);
        Assert.NotEmpty(lines);
        Assert.Empty(loaded.PageErrors);
        Assert.Empty(loaded.ConsoleErrors);
        // The default of OnFailure, for the probe whose method throws. It writes to standard output, because the app
        // goes on, and Blazor's error UI must not show for a failure.
        Assert.Single(loaded.ConsoleLogs, "Probe.0 failed: System.InvalidOperationException");
        Assert.True(errorUi == "none", "Blazor showed #blazor-error-ui, though no fault was raised and no exception was left unhandled.");
    }

    [Theory]
    [InlineData("?fault", "fault-in-turn")]
    [InlineData("?fault", "fault-in-click")]
    [InlineData("?fault=defaults", "fault-in-turn")]
    [InlineData("?fault=defaults", "fault-in-click")]
    public async Task A_fault_is_reported_and_no_code_of_the_app_runs_after_it(string query, string button)
    {
        await using var loaded = await browser.LoadAsync(query, TimeSpan.FromMinutes(1));

        // The three ways into C# work before the fault.
        await loaded.WaitForAsync("() => document.getElementById('ticks').textContent.startsWith('tick ')");
        await loaded.ClickAsync("click");
        await loaded.WaitForAsync("() => document.getElementById('clicks').textContent === '1'");
        Assert.Equal("callback 1", await loaded.EvaluateAsync<string>(
            "() => { conformance.callback(); return document.getElementById('ticks').textContent; }"));

        await loaded.ClickAsync(button);
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!loaded.ConsoleTexts.Any(IsFaultText) && DateTime.UtcNow < end)
            await Task.Delay(50, TestContext.Current.CancellationToken);

        // Twenty of the timer's periods. Nothing calls into C# meanwhile.
        var ticks = await loaded.TextAsync("ticks");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        var ticksLater = await loaded.TextAsync("ticks");
        var errorUi = await loaded.ErrorUiAsync();
        var writtenByFault = loaded.Describe();

        await loaded.ClickAsync("click");
        var callback = await loaded.EvaluateAsync<string>(
            "() => { try { conformance.callback(); return 'returned'; } catch (error) { return 'threw ' + error; } }");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        var ticksLast = await loaded.TextAsync("ticks");
        var clicks = await loaded.TextAsync("clicks");
        var onFault = await loaded.TextAsync("on-fault");
        var afterFault = await loaded.TextAsync("after-fault");

        Output(
            $"""
            {query} {button}
            #on-fault: {onFault}
            #component-on-fault: {await loaded.TextAsync("component-on-fault")}
            #after-fault: {afterFault}
            #ticks: {ticks}, a second later {ticksLater}, after a click and a callback {ticksLast}
            #clicks, 1 before the fault: {clicks}
            #blazor-error-ui: {errorUi}, after a click and a callback {await loaded.ErrorUiAsync()}
            #app: {await loaded.EvaluateAsync<string>("() => document.getElementById('app').innerHTML")}
            JavaScript's call of the C# callback {callback}
            Written by the fault:
            {writtenByFault}
            Written in all, with the click and the callback:
            {loaded.Describe()}
            """);

        // The host writes the fault to standard error with an OnFault and without one, and before it.
        Assert.Contains(loaded.ConsoleTexts, IsFaultText);
        // The host ended the process itself. If it threw first, the loop ends it, with a text that starts the same.
        Assert.DoesNotContain(
            loaded.ConsoleTexts, static text => text.Contains("The fault sink threw", StringComparison.Ordinal));
        Assert.Single(loaded.ConsoleErrors, FaultLine);
        if (query == "?fault")
        {
            Assert.Equal("OnFault had " + FaultType, onFault);
            var texts = loaded.ConsoleTexts;
            Assert.InRange(Array.IndexOf(texts, "OnFault ran"), Array.IndexOf(texts, FaultLine) + 1, texts.Length);
        }
        else
        {
            Assert.Equal("", onFault);
        }

        // Blazor shows its error UI for what is written to standard error. The page stays after the runtime ends, and
        // this is the sign of it that the host relies on, so a Blazor that stops showing it must fail here.
        Assert.True(errorUi != "none", "Blazor did not show #blazor-error-ui for the fault's line in standard error.");
        Assert.Equal(ticks, ticksLater);
        Assert.Equal(ticks, ticksLast);
        Assert.Equal("1", clicks);
        Assert.Equal("", afterFault);
    }

    // The page writes a probe's name as it starts it, and again with its result.
    private static string[] ProbeLines(string[] logs) =>
    [
        .. logs.Where(static text => text.StartsWith("RUNNING ", StringComparison.Ordinal))
            .Select(static text => text["RUNNING ".Length..].TrimEnd(' ', ':'))
            .Select(probe => logs.FirstOrDefault(
                text => text.StartsWith($"PASS {probe}: ", StringComparison.Ordinal) ||
                    text.StartsWith($"FAIL {probe}: ", StringComparison.Ordinal)) ??
                $"FAIL {probe}: the app ended, or stopped answering, as it ran"),
    ];

    // What EndProcess gives the fail-fast. The runtime writes it to the console as a warning, not an error.
    private static bool IsFaultText(string text) =>
        text.Contains("An Oahu fault ended the app: " + FaultType, StringComparison.Ordinal);

    private static void Output(string report) => TestContext.Current.TestOutputHelper?.WriteLine(report);
}
