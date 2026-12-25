using System.Globalization;
using Xunit;

namespace AdamE.Oahu.Blazor.Conformance.Tests;

/// <summary>
/// Razor components derived from OahuComponent, worked as a user would. Each probe loads the app's components anew.
/// </summary>
public sealed class ComponentTests(ConformanceBrowser browser) : IClassFixture<ConformanceBrowser>
{
    [Fact]
    public Task Two_states_changed_together_give_one_render() => ProbeAsync("two-states", async loaded =>
    {
        await loaded.ClickAsync("change-both");
        await WaitForTextAsync(loaded, "two-states", "[0 0][1 1]");
        await SettleAsync(loaded);

        Assert.Equal("[0 0][1 1]", await loaded.TextAsync("two-states"));
    });

    [Fact]
    public Task States_a_child_sets_in_turn_and_resets_give_one_render_that_corrects() => ProbeAsync("turns", async loaded =>
    {
        await loaded.ClickAsync("take-turns");
        await WaitForTextAsync(loaded, "turns", "[0 0][1 0][0 0]");
        await SettleAsync(loaded);

        Assert.Equal("[0 0][1 0][0 0]", await loaded.TextAsync("turns"));
    });

    [Fact]
    public Task A_change_from_a_timer_renders() => ProbeAsync("timer", SettleAsync);

    [Fact]
    public Task A_bound_input_shows_what_the_edit_settled_on() => ProbeAsync("bound-input", async loaded =>
    {
        Assert.Equal("ada", await ValueAsync(loaded, "name"));

        // Another value than the proposed one.
        await EditAsync("  grete  ", "grete");
        // Refused: the value stays, so no delivery follows.
        await EditAsync("grete!", "grete");
        // Trimmed back to the value it had.
        await EditAsync("grete ", "grete");
        // The view model's own change, with no event of the input's component.
        await loaded.ClickAsync("rename");
        await WaitForValueAsync("grace");

        async Task EditAsync(string typed, string settled)
        {
            await loaded.FillAsync("name", typed);
            Assert.Equal(typed, await ValueAsync(loaded, "name"));
            await loaded.BlurAsync("name");
            await WaitForValueAsync(settled);
            await SettleAsync(loaded);
            Assert.Equal(settled, await ValueAsync(loaded, "name"));
        }

        Task WaitForValueAsync(string value) =>
            loaded.WaitForAsync($"() => document.getElementById('name').value === '{value}'");
    });

    [Fact]
    public Task A_keyed_list_adds_moves_and_removes_rows_and_keeps_their_elements() => ProbeAsync("keyed-list", async loaded =>
    {
        await WaitForRowsAsync("ABC");
        await loaded.FillAsync("input-b", "typed");
        await loaded.EvaluateAsync<bool>("() => { window.rowB = document.getElementById('row-b'); return true; }");

        await loaded.ClickAsync("add-row");
        await WaitForRowsAsync("ADBC");
        await loaded.ClickAsync("move-row");
        await WaitForRowsAsync("BADC");
        await loaded.ClickAsync("remove-row");
        await WaitForRowsAsync("BDC");

        Assert.True(await loaded.EvaluateAsync<bool>("() => window.rowB === document.getElementById('row-b')"));
        Assert.Equal("typed", await ValueAsync(loaded, "input-b"));

        Task WaitForRowsAsync(string rows) => loaded.WaitForAsync(
            "() => [...document.querySelectorAll('#rows li')].map(row => row.textContent).join('') === '" + rows + "'");
    });

    [Fact]
    public Task A_removed_component_is_unsubscribed_and_then_closed() => ProbeAsync("removed-component", async loaded =>
    {
        await loaded.ClickAsync("change-removable");
        await WaitForTextAsync(loaded, "removable", "1, render 2");

        await loaded.ClickAsync("remove");
        await loaded.ClickAsync("change-removable");
        await SettleAsync(loaded);
        await loaded.ClickAsync("count");

        Assert.Null(await loaded.FindTextAsync("removable"));
        await WaitForTextAsync(loaded, "counts", "observers 0, renders 2, observers at close 0");
    });

    [Fact]
    public Task A_render_that_throws_shows_the_error_UI_and_the_app_goes_on() => ProbeAsync("failing-render", async loaded =>
    {
        Assert.Equal("none", await loaded.ErrorUiAsync());

        await loaded.ClickAsync("fail");
        await WaitForErrorUiAsync(loaded);

        // The runtime is alive and the other components update.
        await SettleAsync(loaded);
        await loaded.ClickAsync("change-both");
        await WaitForTextAsync(loaded, "two-states", "[0 0][1 1]");
        await loaded.ClickAsync("recover");
        await WaitForTextAsync(loaded, "failing", "2");
        await AssertHandledByBlazorAsync(loaded, "System.TimeZoneNotFoundException: The render threw.");
    }, showsError: true);

    [Fact]
    public Task An_event_from_a_timer_runs_the_callback_and_shows_its_effect() => ProbeAsync("timer-event", async loaded =>
    {
        await loaded.WaitForAsync("() => document.getElementById('notices').textContent.startsWith('notice ')");
        var first = await loaded.TextAsync("notices");
        await loaded.WaitForAsync($"() => document.getElementById('notices').textContent !== '{first}'");
    });

    [Fact]
    public Task A_state_callback_runs_for_a_later_change_and_not_on_load() => ProbeAsync("state-callback", async loaded =>
    {
        await SettleAsync(loaded);
        Assert.Equal("step 1, heard ", await loaded.TextAsync("step"));

        await loaded.ClickAsync("change-step");
        await WaitForTextAsync(loaded, "step", "step 2, heard [2]");
        await SettleAsync(loaded);
        Assert.Equal("step 2, heard [2]", await loaded.TextAsync("step"));
    });

    [Fact]
    public Task A_callback_that_throws_shows_the_error_UI_and_the_app_goes_on() => ProbeAsync("failing-callback", async loaded =>
    {
        await loaded.ClickAsync("fail-callback");
        await WaitForErrorUiAsync(loaded);

        await SettleAsync(loaded);
        await loaded.ClickAsync("run-callback");
        await WaitForTextAsync(loaded, "callback-runs", "2");
        await AssertHandledByBlazorAsync(loaded, "System.TimeZoneNotFoundException: The callback threw.");
    }, showsError: true);

    [Fact]
    public Task A_callback_that_awaits_shows_its_end() => ProbeAsync("awaiting-callback", async loaded =>
    {
        await loaded.ClickAsync("run-awaiting");
        await WaitForTextAsync(loaded, "awaiting", "[][awaiting 2][ended 2]");
    });

    [Fact]
    public Task A_callback_that_throws_after_an_await_shows_the_error_UI_and_the_app_goes_on() =>
        ProbeAsync("failing-awaiting-callback", async loaded =>
        {
            await loaded.ClickAsync("fail-awaiting");
            await WaitForErrorUiAsync(loaded);

            await SettleAsync(loaded);
            await loaded.ClickAsync("run-awaiting");
            // One render after each delivery, and one as each callback ended, also the one that threw.
            await WaitForTextAsync(loaded, "awaiting", "[][awaiting 1][awaiting 1][awaiting 2][ended 2]");
            await AssertHandledByBlazorAsync(
                loaded, "System.TimeZoneNotFoundException: The callback threw after an await.");
        }, showsError: true);

    // The probe's own checks are that nothing reached the console as an error and that the error UI is hidden.
    [Fact]
    public Task A_call_given_Closed_is_cancelled_with_its_component() => ProbeAsync("cancelled-call", async loaded =>
    {
        await loaded.ClickAsync("start-search");
        await WaitForTextAsync(loaded, "search-status", "running");

        await loaded.ClickAsync("remove-search");
        await WaitForTextAsync(loaded, "search-status", "cancelled, the handler ends closed");
        await SettleAsync(loaded);
        Assert.Null(await loaded.FindTextAsync("start-search"));
    });

    [Fact]
    public Task A_component_that_loads_its_model_observes_it_afterwards() => ProbeAsync("loading", async loaded =>
    {
        Assert.Equal("loading", await loaded.TextAsync("loading"));
        await loaded.ClickAsync("end-load");
        await WaitForTextAsync(loaded, "loading", "loaded 0");

        await loaded.ClickAsync("change-loaded");
        await WaitForTextAsync(loaded, "loading", "loaded 1");
        await loaded.ClickAsync("count");
        await WaitForTextAsync(loaded, "load-log", "Observe returned, heard 1, observers 1, subscriptions 1");
    });

    // The user leaves while the view model loads. The code after the await runs all the same, once the component is gone.
    // The state has no observer then, and never had one: a component that subscribed and left again would be counted.
    // The probe's own checks are that nothing reached the console as an error and that the error UI is hidden.
    [Fact]
    public Task A_component_removed_while_it_loads_its_model_does_not_observe_it() => ProbeAsync("left-loading", async loaded =>
    {
        Assert.Equal("loading", await loaded.TextAsync("loading"));
        await loaded.ClickAsync("leave-loading");
        await loaded.WaitForAsync("() => document.getElementById('loading') === null");

        await loaded.ClickAsync("end-load");
        await loaded.ClickAsync("change-loaded");
        await SettleAsync(loaded);
        await loaded.ClickAsync("count");
        await WaitForTextAsync(loaded, "load-log", "Observe returned, observers 0, subscriptions 0");
    });

    // The mounts' exporters are generated, and found by an attribute of the trimmed app's assembly.
    [Fact]
    public Task A_stack_opens_a_book_and_closes_it_after_its_component_left() => ProbeAsync("stack", async loaded =>
    {
        Assert.Null(await loaded.FindTextAsync("book"));

        await loaded.ClickAsync("open-book");
        await WaitForTextAsync(loaded, "book", "Emma");
        await loaded.ClickAsync("change-title");
        await WaitForTextAsync(loaded, "book", "Emma, revised");

        await loaded.ClickAsync("pop-book");
        await loaded.WaitForAsync("() => document.getElementById('book') === null");
        await SettleAsync(loaded);
        // A click renders the log.
        await loaded.ClickAsync("stack-log");
        await WaitForTextAsync(loaded, "stack-log", "component unsubscribed, owned disposed");
    });

    // Loads the page, which writes RUNNING and the probe's name to its console, and writes its pass there after it. A
    // question the page does not answer in time throws with all the page wrote, so with the name.
    private async Task ProbeAsync(string probe, Func<LoadedPage, Task> work, bool showsError = false)
    {
        // Less than the CI job's limit, so that the job names the probe that hangs.
        await using var loaded = await browser.LoadAsync("?components=" + probe, TimeSpan.FromMinutes(1));
        try
        {
            await loaded.WaitForAsync("() => document.getElementById('ticking') !== null");
            Assert.Single(loaded.ConsoleLogs, text => text.TrimEnd(' ') == $"RUNNING {probe}:");
            await work(loaded);
            Assert.Empty(loaded.PageErrors);
            if (!showsError)
            {
                Assert.Empty(loaded.ConsoleErrors);
                Assert.Equal("none", await loaded.ErrorUiAsync());
            }

            await loaded.EvaluateAsync<bool>($"() => {{ console.log('PASS {probe}'); return true; }}");
        }
        catch (Exception exception)
        {
            Output($"FAIL {probe}: {exception.Message}");
            throw;
        }
        finally
        {
            Output(loaded.Describe());
        }
    }

    // Three more of the timer's changes, each shown by a component whose event handlers never ran. A render that should
    // not come would have come by then, and the runtime is alive.
    private static async Task SettleAsync(LoadedPage loaded)
    {
        var ticks = int.Parse(await loaded.TextAsync("ticking"), CultureInfo.InvariantCulture) + 3;
        await loaded.WaitForAsync($"() => Number(document.getElementById('ticking').textContent) >= {ticks}");
    }

    private static Task WaitForErrorUiAsync(LoadedPage loaded) => loaded.WaitForAsync(
        "() => getComputedStyle(document.getElementById('blazor-error-ui')).display !== 'none'");

    // Blazor wrote the exception once, nothing else went wrong up to now, and it was no fault. The error UI cannot tell,
    // because it stays shown after the first error.
    private static async Task AssertHandledByBlazorAsync(LoadedPage loaded, string exception)
    {
        await SettleAsync(loaded);
        Assert.Contains(exception, Assert.Single(loaded.ConsoleErrors), StringComparison.Ordinal);
        Assert.DoesNotContain(
            loaded.ConsoleTexts, static text => text.Contains("Oahu fault", StringComparison.Ordinal));
    }

    // An element that is not there yet is waited for too. Playwright ends the wait at once if the condition throws.
    private static Task WaitForTextAsync(LoadedPage loaded, string id, string text) =>
        loaded.WaitForAsync($"() => document.getElementById('{id}')?.textContent === '{text}'");

    private static Task<string> ValueAsync(LoadedPage loaded, string id) =>
        loaded.EvaluateAsync<string>($"() => document.getElementById('{id}').value");

    private static void Output(string report) => TestContext.Current.TestOutputHelper?.WriteLine(report);
}
