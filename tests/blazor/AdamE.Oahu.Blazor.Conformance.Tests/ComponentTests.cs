using Microsoft.Playwright;
using Xunit;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>
/// Razor components derived from OahuComponent, worked as a user would. Each test loads the app's ?components page
/// anew.
/// </summary>
public sealed class ComponentTests(ConformanceBrowser browser) : IClassFixture<ConformanceBrowser>
{
    [Fact]
    public async Task Two_states_changed_together_give_one_render()
    {
        await using var loaded = await LoadAsync();

        await loaded.Page.ClickAsync("#change-both");
        await WaitForTextAsync(loaded, "two-states", "[0 0][1 1]");
        await SettleAsync(loaded);

        Assert.Equal("[0 0][1 1]", await loaded.TextAsync("two-states"));
        AssertNothingWrong(loaded);
    }

    [Fact]
    public async Task A_change_from_a_timer_renders()
    {
        await using var loaded = await LoadAsync();

        await SettleAsync(loaded);

        AssertNothingWrong(loaded);
    }

    [Fact]
    public async Task A_bound_input_shows_what_the_edit_settled_on()
    {
        await using var loaded = await LoadAsync();
        var name = loaded.Page.Locator("#name");
        Assert.Equal("ada", await name.InputValueAsync());

        // Another value than the proposed one.
        await EditAsync("  grete  ", "grete");
        // Refused: the value stays, so no delivery follows.
        await EditAsync("grete!", "grete");
        // Trimmed back to the value it had.
        await EditAsync("grete ", "grete");
        // The view model's own change, with no event of the input's component.
        await loaded.Page.ClickAsync("#rename");
        await WaitForValueAsync(loaded, "grace");
        AssertNothingWrong(loaded);

        async Task EditAsync(string typed, string settled)
        {
            await name.FillAsync(typed);
            Assert.Equal(typed, await name.InputValueAsync());
            await name.BlurAsync();
            await WaitForValueAsync(loaded, settled);
            await SettleAsync(loaded);
            Assert.Equal(settled, await name.InputValueAsync());
        }
    }

    [Fact]
    public async Task A_keyed_list_adds_moves_and_removes_rows_and_keeps_their_elements()
    {
        await using var loaded = await LoadAsync();
        var page = loaded.Page;
        Assert.Equal("ABC", await RowsAsync());
        await page.FillAsync("#row-b input", "typed");
        await page.EvaluateAsync("() => { window.rowB = document.getElementById('row-b'); }");

        await page.ClickAsync("#add-row");
        await WaitForRowsAsync("ADBC");
        await page.ClickAsync("#move-row");
        await WaitForRowsAsync("BADC");
        await page.ClickAsync("#remove-row");
        await WaitForRowsAsync("BDC");

        Assert.True(await page.EvaluateAsync<bool>("() => window.rowB === document.getElementById('row-b')"));
        Assert.Equal("typed", await page.InputValueAsync("#row-b input"));
        AssertNothingWrong(loaded);

        async Task<string> RowsAsync() => string.Concat(await page.Locator("#rows li").AllTextContentsAsync());

        async Task WaitForRowsAsync(string rows)
        {
            await page.WaitForFunctionAsync(
                "rows => [...document.querySelectorAll('#rows li')].map(row => row.textContent).join('') === rows", rows);
        }
    }

    [Fact]
    public async Task A_removed_component_is_unsubscribed_and_then_closed()
    {
        await using var loaded = await LoadAsync();
        var page = loaded.Page;
        await page.ClickAsync("#change-removable");
        await WaitForTextAsync(loaded, "removable", "1, render 2");

        await page.ClickAsync("#remove");
        await page.ClickAsync("#change-removable");
        await SettleAsync(loaded);
        await page.ClickAsync("#count");

        Assert.Equal(0, await page.Locator("#removable").CountAsync());
        await WaitForTextAsync(loaded, "counts", "observers 0, renders 2, observers at close 0");
        AssertNothingWrong(loaded);
    }

    [Fact]
    public async Task A_render_that_throws_shows_the_error_UI_and_the_app_goes_on()
    {
        await using var loaded = await LoadAsync();
        var page = loaded.Page;
        Assert.Equal("none", await loaded.ErrorUiAsync());

        await page.ClickAsync("#fail");
        await page.WaitForFunctionAsync(
            "() => getComputedStyle(document.getElementById('blazor-error-ui')).display !== 'none'");

        await SettleAsync(loaded);
        await page.ClickAsync("#change-both");
        await WaitForTextAsync(loaded, "two-states", "[0 0][1 1]");
        await page.ClickAsync("#recover");
        await WaitForTextAsync(loaded, "failing", "2");
        TestContext.Current.TestOutputHelper?.WriteLine(loaded.Describe());
        Assert.Contains(
            loaded.ConsoleErrors,
            static text => text.Contains("System.TimeZoneNotFoundException: The render threw.", StringComparison.Ordinal));
        Assert.DoesNotContain(
            loaded.ConsoleTexts, static text => text.Contains("Oahu fault", StringComparison.Ordinal));
        Assert.Empty(loaded.PageErrors);
    }

    private async Task<LoadedPage> LoadAsync()
    {
        var loaded = await browser.LoadAsync("?components");
        await loaded.Page.WaitForSelectorAsync("#ticking");
        return loaded;
    }

    // Three more of the timer's changes, each shown by a component whose event handlers never ran. A render that should
    // not come would have come by then, and the runtime is alive.
    private static async Task SettleAsync(LoadedPage loaded)
    {
        var ticks = int.Parse(await loaded.TextAsync("ticking"), System.Globalization.CultureInfo.InvariantCulture);
        await loaded.Page.WaitForFunctionAsync(
            "ticks => Number(document.getElementById('ticking').textContent) >= ticks", ticks + 3);
    }

    private static Task<IJSHandle> WaitForTextAsync(LoadedPage loaded, string id, string text) =>
        loaded.Page.WaitForFunctionAsync(
            "([id, text]) => document.getElementById(id).textContent === text", new[] { id, text });

    private static Task<IJSHandle> WaitForValueAsync(LoadedPage loaded, string value) =>
        loaded.Page.WaitForFunctionAsync("value => document.getElementById('name').value === value", value);

    private static void AssertNothingWrong(LoadedPage loaded)
    {
        Assert.Empty(loaded.PageErrors);
        Assert.Empty(loaded.ConsoleErrors);
    }
}
