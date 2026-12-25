using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>What a <see cref="ScriptedComponent"/> does, and what it did.</summary>
internal sealed class Script
{
    internal Action<ScriptedComponent>? OnInitialized { get; init; }

    internal Func<ScriptedComponent, Task>? OnInitializedAsync { get; init; }

    /// <summary>Runs as Blazor sets the component's parameters, first and with each render of its parent.</summary>
    internal Action? OnParametersSet { get; init; }

    /// <summary>The text of a render.</summary>
    internal Func<string> Text { get; init; } = static () => "";

    /// <summary>The child a render shows, if any.</summary>
    internal Func<Script?> Child { get; init; } = static () => null;

    internal Func<bool> ShouldRender { get; init; } = static () => true;

    /// <summary>What an override of OnAfterRender does, which does not call the base.</summary>
    internal Action<bool>? OnAfterRender { get; init; }

    internal Func<bool, Task>? OnAfterRenderAsync { get; init; }

    internal Action? OnClosed { get; init; }

    /// <summary>Replaces the call of <see cref="OnClosed"/>, as an override of OnClosedAsync does.</summary>
    internal Func<ValueTask>? OnClosedAsync { get; init; }

    /// <summary>The text of each render so far.</summary>
    internal List<string> Renders { get; } = [];

    /// <summary>The component, once Blazor has initialized it.</summary>
    internal ScriptedComponent? Component { get; set; }
}

internal sealed class ScriptedComponent : OahuComponent
{
    [Parameter]
    public Script Script { get; set; } = new();

    internal CancellationToken Token => Closed;

    internal void ObserveState<T>(IOahuState<T> state) => Observe(state);

    internal void ObserveState<T>(IOahuState<T> state, Action<T> onChange) => Observe(state, onChange);

    internal void ObserveEvents<T>(IOahuEvents<T> events, Action<T> onEvent) => Observe(events, onEvent);

    internal void ObserveState<T>(IOahuState<T> state, Func<T, Task> onChange) => Observe(state, onChange);

    internal void ObserveEvents<T>(IOahuEvents<T> events, Func<T, Task> onEvent) => Observe(events, onEvent);

    internal void ObserveList<T>(IOahuKeyedList<T> list)
        where T : IOahuKeyed => Observe(list);

    // How a subclass writes the call, so that the compiler picks the overload of the component itself.
    internal void ObserveWithAsyncLambda(IOahuEvents<int> events, IOahuState<int> state, Func<int, Task> work)
    {
        Observe(events, async value => await work(value));
        Observe(state, async value => await work(value));
    }

    internal void ObserveWithTaskMethod(IOahuEvents<int> events, IOahuState<int> state, Func<int, Task> work)
    {
        Observe(events, WorkAsync);
        Observe(state, WorkAsync);

        Task WorkAsync(int value) => work(value);
    }

    internal void ObserveWithoutTask(IOahuEvents<int>[] events, IOahuState<int>[] states, List<int> heard)
    {
        var last = 0;
        Observe(events[0], value => last = value);
        Observe(states[0], value => last = value);
        Observe(events[1], Keep);
        Observe(states[1], Keep);
        Observe(events[2], value => { heard.Add(value + last); });
        Observe(states[2], heard.Add);
        Observe(events[3], _ => throw new ArithmeticException());
        Observe(states[3], _ => throw new ArithmeticException());

        void Keep(int value) => heard.Add(value);
    }

    /// <summary>Asks Blazor for a render, as the subclass's own code can.</summary>
    internal void Render() => StateHasChanged();

    internal Task DisposeAsync() => ((IAsyncDisposable)this).DisposeAsync().AsTask();

    protected override void OnInitialized()
    {
        Script.Component = this;
        Script.OnInitialized?.Invoke(this);
    }

    protected override Task OnInitializedAsync() => Script.OnInitializedAsync?.Invoke(this) ?? Task.CompletedTask;

    protected override void OnParametersSet() => Script.OnParametersSet?.Invoke();

    protected override bool ShouldRender() => Script.ShouldRender();

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        var text = Script.Text();
        Script.Renders.Add(text);
        builder.AddContent(0, text);
        if (Script.Child() is { } child)
        {
            builder.OpenComponent<ScriptedComponent>(1);
            builder.SetKey(child);
            builder.AddAttribute(2, nameof(Script), child);
            builder.CloseComponent();
        }
    }

    protected override void OnAfterRender(bool firstRender) => Script.OnAfterRender?.Invoke(firstRender);

    protected override Task OnAfterRenderAsync(bool firstRender) =>
        Script.OnAfterRenderAsync?.Invoke(firstRender) ?? Task.CompletedTask;

    protected override void OnClosed() => Script.OnClosed?.Invoke();

    protected override ValueTask OnClosedAsync() => Script.OnClosedAsync?.Invoke() ?? base.OnClosedAsync();
}
