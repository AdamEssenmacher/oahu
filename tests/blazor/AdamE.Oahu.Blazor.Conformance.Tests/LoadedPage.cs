using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>A loaded page, with everything it wrote to the console and every error it let go.</summary>
internal sealed class LoadedPage : IAsyncDisposable
{
    private readonly ConcurrentQueue<(string Type, string Text)> _console = new();
    private readonly ConcurrentQueue<string> _pageErrors = new();

    // Before the page navigates, so nothing is missed.
    internal LoadedPage(IPage page)
    {
        Page = page;
        page.Console += (_, message) => _console.Enqueue((message.Type, message.Text));
        page.PageError += (_, error) => _pageErrors.Enqueue(error);
        page.Crash += (_, _) => _pageErrors.Enqueue("The browser's page crashed.");
    }

    internal IPage Page { get; }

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

    internal async Task<string> TextAsync(string id) => await Page.Locator("#" + id).TextContentAsync() ?? "";

    /// <summary>Whether Blazor shows its bar for unhandled errors: the element's display style.</summary>
    internal async Task<string> ErrorUiAsync() => await Page.EvaluateAsync<string>(
        "() => getComputedStyle(document.getElementById('blazor-error-ui')).display");

    public async ValueTask DisposeAsync() => await Page.CloseAsync();

    private string[] TextsOf(string type) =>
        [.. _console.Where(message => message.Type == type).Select(static message => message.Text)];
}
