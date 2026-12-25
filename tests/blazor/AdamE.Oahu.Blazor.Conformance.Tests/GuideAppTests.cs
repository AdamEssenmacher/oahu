using Xunit;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>
/// The app of docs/getting-started-blazor.md, built from the packed packages. The tests are explicit, because the
/// published app is another one than the other tests': tests/blazor/package/check-guide-app.sh runs them alone.
/// </summary>
public sealed class GuideAppTests(ConformanceBrowser browser) : IClassFixture<ConformanceBrowser>
{
    private const string Rows = "[...document.querySelectorAll('li')].map(row => row.textContent).join(',')";

    private static readonly TimeSpan s_limit = TimeSpan.FromMinutes(2);

    [Fact(Explicit = true)]
    public async Task The_counter_increments_and_resets()
    {
        await using var loaded = await browser.LoadAsync("", s_limit);

        await WaitForPageTextAsync(loaded, "Count: 41");
        await loaded.ClickButtonAsync("Increment");
        await WaitForPageTextAsync(loaded, "Count: 42");
        await loaded.ClickButtonAsync("Reset");
        await WaitForPageTextAsync(loaded, "Count: 41");

        await AssertNoErrorAsync(loaded);
    }

    // From the mounted screen: the mount found the exporter that the packed generator wrote, in the trimmed app.
    [Fact(Explicit = true)]
    public async Task The_shopping_list_adds_what_the_edit_settled_on_and_shows_the_message_for_a_while()
    {
        await using var loaded = await LoadShoppingListAsync();

        await loaded.FillAsync("new-item", "  Tea ");
        await loaded.ClickButtonAsync("Add");
        await WaitForRowsAsync(loaded, "Tea");
        await WaitForPageTextAsync(loaded, "Tea was added.");
        Assert.Equal("", await loaded.EvaluateAsync<string>("() => document.getElementById('new-item').value"));

        await loaded.ClickButtonAsync("Load the usual");
        await WaitForRowsAsync(loaded, "Milk,Bread,Tea");
        await loaded.WaitForAsync("() => document.querySelector('[role=status]').textContent === ''");

        await AssertNoErrorAsync(loaded);
    }

    // The load and the message's delay are both running as the user leaves, and the check comes after both would have
    // ended by themselves. That neither reports an error is all this checks: nothing in the app shows what became of
    // them, and the conformance app's cancelled-call probe sees a cancellation.
    [Fact(Explicit = true)]
    public async Task Leaving_the_shopping_list_while_it_loads_reports_nothing()
    {
        await using var loaded = await LoadShoppingListAsync();

        await loaded.FillAsync("new-item", "Tea");
        await loaded.ClickButtonAsync("Add");
        await WaitForRowsAsync(loaded, "Tea");
        // All in the page, because the load takes half a second and the driver's own steps can take longer. The rows
        // are read two browser tasks after the click, when those of a load that had already ended would show. The
        // message goes when its delay ends, so the delay runs while the message shows.
        var left = await loaded.EvaluateAsync<string>(
            $$"""
            async () => {
                [...document.querySelectorAll('button')].find(b => b.textContent === 'Load the usual').click();
                for (let i = 0; i < 2; i++)
                    await new Promise(resolve => setTimeout(resolve));
                const left = {{Rows}} + ': ' + document.querySelector('[role=status]').textContent;
                {{Link("Counter")}}.click();
                return left;
            }
            """);
        Assert.Equal("Tea: Tea was added.", left);
        await WaitForPageTextAsync(loaded, "Count: 41");
        await loaded.ClickButtonAsync("Increment");
        await WaitForPageTextAsync(loaded, "Count: 42");
        // Longer than the message's three seconds, which began before the user left.
        await Task.Delay(TimeSpan.FromSeconds(3.5), TestContext.Current.CancellationToken);

        await AssertNoErrorAsync(loaded);
    }

    private async Task<LoadedPage> LoadShoppingListAsync()
    {
        var loaded = await browser.LoadAsync("", s_limit);
        try
        {
            await WaitForPageTextAsync(loaded, "Count: 41");
            await FollowAsync(loaded, "Shopping list");
            await loaded.WaitForAsync("() => document.getElementById('new-item') !== null");
            return loaded;
        }
        catch
        {
            await loaded.DisposeAsync();
            throw;
        }
    }

    private static Task FollowAsync(LoadedPage loaded, string link) => loaded.EvaluateAsync<bool>(
        $"() => {{ {Link(link)}.click(); return true; }}");

    private static string Link(string text) =>
        $"[...document.querySelectorAll('a')].find(a => a.textContent === '{text}')";

    private static Task WaitForPageTextAsync(LoadedPage loaded, string text) =>
        loaded.WaitForAsync($"() => document.getElementById('app').innerText.includes('{text}')");

    private static Task WaitForRowsAsync(LoadedPage loaded, string rows) =>
        loaded.WaitForAsync($"() => {Rows} === '{rows}'");

    private static async Task AssertNoErrorAsync(LoadedPage loaded)
    {
        Assert.Equal("none", await loaded.ErrorUiAsync());
        Assert.True(loaded.PageErrors.Length == 0 && loaded.ConsoleErrors.Length == 0, loaded.Describe());
        // A failure, such as what closing the mount threw, shows no error bar. The guide's OnFailure writes it to
        // standard output with these words, as the host does without one.
        Assert.DoesNotContain(loaded.ConsoleLogs, static text => text.Contains(" failed: ", StringComparison.Ordinal));
    }
}
