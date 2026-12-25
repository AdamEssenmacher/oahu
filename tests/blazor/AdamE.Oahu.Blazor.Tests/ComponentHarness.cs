using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.Logging.Abstractions;

// Blazor advises against its render tree's types because they can change. A renderer cannot be written without them.
#pragma warning disable BL0006

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>
/// A real loop on the Blazor host, with its drains run by hand, and a minimal Blazor renderer. It shows
/// <see cref="ScriptedComponent"/>s under one parent, which can remove them, or a <see cref="Page"/>.
/// </summary>
internal sealed class ComponentHarness : IDisposable
{
    private readonly TestRenderer _renderer;
    private Parent? _parent;

    internal ComponentHarness()
    {
        Initializer = new LoopInitializer(isBrowser: true, isMultithreaded: false, Pump.CreateHost);
        _renderer = new TestRenderer(Initializer);
    }

    internal ManualPump Pump { get; } = new();

    /// <summary>Not started: the first component that observes a source starts it.</summary>
    internal LoopInitializer Initializer { get; }

    /// <summary>What reached Blazor's handling of an unhandled exception.</summary>
    internal List<Exception> Unhandled => _renderer.Unhandled;

    /// <summary>Runs in Blazor's handling of an unhandled exception, after it is added to <see cref="Unhandled"/>.</summary>
    internal Action? OnUnhandled { set => _renderer.OnUnhandled = value; }

    /// <summary>What Blazor's handling of an unhandled exception throws, if set.</summary>
    internal Exception? HandlingFailure { set => _renderer.HandlingFailure = value; }

    /// <summary>What reached the error boundary, if the components are shown in one.</summary>
    internal List<Exception> Caught { get; } = [];

    /// <summary>Runs as an error boundary catches an exception, after it is added to <see cref="Caught"/>.</summary>
    internal Action? OnCaught { get; set; }

    internal void Show(params Script[] scripts) => Show(inErrorBoundary: false, scripts);

    internal void Show(bool inErrorBoundary, params Script[] scripts)
    {
        _parent = new Parent(this, inErrorBoundary, [.. scripts]);
        _renderer.Show(_parent);
    }

    /// <summary>Shows a root component of the test's own.</summary>
    internal void Show(Page page)
    {
        page.Initializer = Initializer;
        _renderer.Show(page);
    }

    /// <summary>
    /// Runs the action as a call from JavaScript that reaches C#, such as a browser event: at once, or, while a render
    /// runs, after its batch and before the after-render calls of that batch. A render that the action asks for runs
    /// before the action goes on.
    /// </summary>
    internal void CallFromJavaScript(Action action) => _renderer.Schedule(action);

    /// <summary>Renders the parent again, which renders its components again.</summary>
    internal void RenderParent() => _parent!.Render();

    /// <summary>Has the parent render without the component, so that Blazor disposes it.</summary>
    internal void Remove(Script script)
    {
        _parent!.Scripts.Remove(script);
        _parent.Render();
    }

    public void Dispose()
    {
        _renderer.Dispose();
        Initializer.Loop?.Dispose();
    }

    private sealed class Parent(ComponentHarness harness, bool inErrorBoundary, List<Script> scripts) : ComponentBase
    {
        internal List<Script> Scripts => scripts;

        internal void Render() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            foreach (var script in scripts)
            {
                if (inErrorBoundary)
                {
                    builder.OpenComponent<Boundary>(0);
                    builder.SetKey(script);
                    builder.AddAttribute(1, nameof(Boundary.Harness), harness);
                    builder.AddAttribute(2, nameof(Boundary.ChildContent), (RenderFragment)(inner => Add(inner, script)));
                    builder.CloseComponent();
                }
                else
                {
                    Add(builder, script);
                }
            }
        }

        private static void Add(RenderTreeBuilder builder, Script script)
        {
            builder.OpenComponent<ScriptedComponent>(3);
            builder.SetKey(script);
            builder.AddAttribute(4, nameof(ScriptedComponent.Script), script);
            builder.CloseComponent();
        }
    }

    private sealed class Boundary : ErrorBoundaryBase
    {
        [Parameter]
        public required ComponentHarness Harness { get; set; }

        protected override Task OnErrorAsync(Exception exception)
        {
            Harness.Caught.Add(exception);
            Harness.OnCaught?.Invoke();
            return Task.CompletedTask;
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (CurrentException is null)
                builder.AddContent(0, ChildContent);
        }
    }

    // Renders on the calling thread, as Blazor WebAssembly does, and shows nothing. Its queue is that of
    // WebAssemblyRenderer: a call from JavaScript waits for the one that runs, a render asked for while a call runs is
    // not deferred, and the after-render calls of a batch during which a call came wait behind that call.
    private sealed class TestRenderer(LoopInitializer initializer)
        : Renderer(new NoServices(), NullLoggerFactory.Instance, new Activator(initializer))
    {
        private readonly Queue<Action> _calls = new();
        private bool _isCallRunning;

        internal List<Exception> Unhandled { get; } = [];

        internal Action? OnUnhandled { get; set; }

        internal Exception? HandlingFailure { get; set; }

        public override Dispatcher Dispatcher { get; } = new InlineDispatcher();

        internal void Show(IComponent root)
        {
            var shown = RenderRootComponentAsync(AssignRootComponentId(root));
            if (!shown.IsCompletedSuccessfully)
                throw new InvalidOperationException("The first render did not end.", shown.Exception);
        }

        protected override void HandleException(Exception exception)
        {
            Unhandled.Add(exception);
            OnUnhandled?.Invoke();
            if (HandlingFailure is { } failure)
                throw failure;
        }

        internal void Schedule(Action call)
        {
            _calls.Enqueue(call);
            if (_isCallRunning)
                return;

            _isCallRunning = true;
            try
            {
                while (_calls.TryDequeue(out var next))
                    next();
            }
            finally
            {
                _isCallRunning = false;
            }
        }

        protected override void ProcessPendingRender()
        {
            if (_isCallRunning)
                base.ProcessPendingRender();
            else
                Schedule(base.ProcessPendingRender);
        }

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
        {
            if (_calls.Count == 0)
                return Task.CompletedTask;

            var shown = new TaskCompletionSource();
            Schedule(shown.SetResult);
            return shown.Task;
        }
    }

    private sealed class Activator(LoopInitializer initializer) : IComponentActivator
    {
        // Each component of the host's takes its initializer by a property of this name.
        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)System.Activator.CreateInstance(componentType)!;
            componentType.GetProperty("Initializer", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(component, initializer);
            return component;
        }
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class InlineDispatcher : Dispatcher
    {
        public override bool CheckAccess() => true;

        public override Task InvokeAsync(Action workItem)
        {
            workItem();
            return Task.CompletedTask;
        }

        public override Task InvokeAsync(Func<Task> workItem) => workItem();

        public override Task<TResult> InvokeAsync<TResult>(Func<TResult> workItem) => Task.FromResult(workItem());

        public override Task<TResult> InvokeAsync<TResult>(Func<Task<TResult>> workItem) => workItem();
    }
}
