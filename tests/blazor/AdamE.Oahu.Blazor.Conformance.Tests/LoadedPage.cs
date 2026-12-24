using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Playwright;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>A loaded page, with everything it wrote to the console and every error it let go.</summary>
/// <remarks>
/// A page whose thread is busy answers nothing, and Playwright does not bound every question. So the browser's page is
/// private here, and each question is bounded by what is left of the page's one time limit. What the page wrote to the
/// console before it stopped answering is still here.
/// </remarks>
internal sealed class LoadedPage : IAsyncDisposable
{
    private readonly ConcurrentQueue<(string Type, string Text)> _console = new();
    private readonly ConcurrentQueue<string> _pageErrors = new();
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly IPage _page;
    private readonly TimeSpan _limit;

    // Before the page navigates, so nothing is missed.
    internal LoadedPage(IPage page, TimeSpan limit)
    {
        _page = page;
        _limit = limit;
        page.Console += (_, message) => _console.Enqueue((message.Type, message.Text));
        page.PageError += (_, error) => _pageErrors.Enqueue(error);
        page.Crash += (_, _) => _pageErrors.Enqueue("The browser's page crashed.");
    }

    /// <summary>The console's errors, where a browser shows what C# writes to standard error.</summary>
    internal string[] ConsoleErrors => TextsOf("error");

    /// <summary>The console's plain logs, where a browser shows what C# writes to standard output.</summary>
    internal string[] ConsoleLogs => TextsOf("log");

    internal string[] ConsoleTexts => [.. _console.Select(static message => message.Text)];

    /// <summary>The exceptions no code of the page caught.</summary>
    internal string[] PageErrors => [.. _pageErrors];

    internal string Describe() => string.Join(
        Environment.NewLine,
        _console.Select(static message => $"console {message.Type}: {message.Text}")
            .Concat(_pageErrors.Select(static error => "page error: " + error)));

    internal async Task GoToAsync(string address) => await AskAsync(_page.GotoAsync(address), "to load");

    /// <summary>The element's text, or null if the page has no such element.</summary>
    internal async Task<string?> FindTextAsync(string id) => await EvaluateAsync<string?>(
        $"() => document.getElementById('{id}')?.textContent ?? null");

    internal async Task<string> TextAsync(string id) => await FindTextAsync(id) ?? "";

    /// <summary>Whether Blazor shows its bar for unhandled errors: the element's display style.</summary>
    internal async Task<string> ErrorUiAsync() => await EvaluateAsync<string>(
        "() => getComputedStyle(document.getElementById('blazor-error-ui')).display");

    internal async Task ClickAsync(string id) => await AskAsync(
        AnswerAsync(_page.ClickAsync("#" + id)), "to take a click on #" + id);

    /// <summary>Clicks the button of this name, which its text gives it.</summary>
    internal async Task ClickButtonAsync(string name) => await AskAsync(
        AnswerAsync(_page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync()),
        "to take a click on the button " + name);

    /// <summary>Puts the text in the input, as typing does, and leaves the focus there.</summary>
    internal async Task FillAsync(string id, string text) => await AskAsync(
        AnswerAsync(_page.FillAsync("#" + id, text)), "to take text in #" + id);

    /// <summary>Takes the focus from the input, for which the browser raises its change event.</summary>
    internal async Task BlurAsync(string id) => await AskAsync(
        AnswerAsync(_page.Locator("#" + id).BlurAsync()), "to take the focus from #" + id);

    internal async Task WaitForAsync(string condition) =>
        await AskAsync(_page.WaitForFunctionAsync(condition), "for " + condition);

    internal async Task<T> EvaluateAsync<T>(string script) => await AskAsync(_page.EvaluateAsync<T>(script), "for " + script);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _page.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is TimeoutException or PlaywrightException)
        {
            // A page whose thread is busy may not close. The browser goes at the end, and the page with it.
        }
    }

    // Playwright's own time limits throw a TimeoutException too.
    private async Task<T> AskAsync<T>(Task<T> answer, string question)
    {
        try
        {
            var left = _limit - _elapsed.Elapsed;
            return await answer.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                $"The page did not answer in time. It was asked {question}. It had written:{Environment.NewLine}{Describe()}",
                exception);
        }
    }

    private static async Task<bool> AnswerAsync(Task action)
    {
        await action;
        return true;
    }

    private string[] TextsOf(string type) =>
        [.. _console.Where(message => message.Type == type).Select(static message => message.Text)];
}
