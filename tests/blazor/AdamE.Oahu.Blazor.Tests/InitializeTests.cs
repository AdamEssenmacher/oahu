using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>
/// The rules of <see cref="OahuScreens.Initialize()"/>. It throws on desktop .NET, so the rules that follow its runtime
/// checks are tested on an initializer that is told it runs in a browser.
/// </summary>
[Collection(ConsoleOutput.Collection)]
public sealed class InitializeTests
{
    [Fact]
    public void Outside_a_browser_both_overloads_throw()
    {
        var thrown = Assert.Throws<PlatformNotSupportedException>(static () => OahuScreens.Initialize());
        // The first says where the host runs, and the others where a component and its view model are tested.
        Assert.Contains("runs only in a browser", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(
            "A component that observes or mounts is tested in a browser.", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("Its view model is tested with OahuTestLoop.", thrown.Message, StringComparison.Ordinal);
        Assert.Throws<PlatformNotSupportedException>(static () => OahuScreens.Initialize(new OahuHostOptions()));
        Assert.Throws<ArgumentNullException>(static () => OahuScreens.Initialize(null!));
    }

    [Fact]
    public void On_a_multithreaded_browser_runtime_it_throws_and_creates_no_loop()
    {
        var initializer = new LoopInitializer(isBrowser: true, isMultithreaded: true, new ManualPump().CreateHost);

        var thrown = Assert.Throws<PlatformNotSupportedException>(() => initializer.Start(null));

        Assert.Contains("single-threaded WebAssembly", thrown.Message, StringComparison.Ordinal);
        Assert.Null(initializer.Loop);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Once_the_loop_exists_a_call_does_nothing_and_one_with_options_throws(bool createdWithOptions)
    {
        var hosts = 0;
        var pump = new ManualPump();
        var initializer = InBrowser(options =>
        {
            hosts++;
            return pump.CreateHost(options);
        });
        initializer.Start(createdWithOptions ? new OahuHostOptions() : null);
        using var loop = initializer.Loop;
        Assert.NotNull(loop);

        initializer.Start(null);
        Assert.Throws<InvalidOperationException>(() => initializer.Start(new OahuHostOptions()));

        Assert.Same(loop, initializer.Loop);
        Assert.Equal(1, hosts);
    }

    [Fact]
    public void A_loop_the_app_created_makes_it_throw_until_that_loop_is_disposed()
    {
        var pump = new ManualPump();
        var own = pump.CreateHost();
        var initializer = InBrowser(pump.CreateHost);
        using (new OahuLoop(own, own, own))
        {
            Assert.Throws<InvalidOperationException>(() => initializer.Start(null));
            Assert.Null(initializer.Loop);
        }

        initializer.Start(null);
        using var loop = initializer.Loop;
        Assert.NotNull(loop);
    }

    [Fact]
    public void The_options_reach_the_loop()
    {
        var failures = new List<Exception>();
        var faults = new List<Exception>();
        var traced = new List<OahuTraceKind>();
        var ended = new List<Exception>();
        var pump = new ManualPump();
        var initializer = InBrowser(options => new BlazorMainThreadHost(
            options, ended.Add, static message => throw new InvalidOperationException(message), pump.Schedule));
        initializer.Start(new OahuHostOptions
        {
            OnFailure = failure => failures.Add(failure.Exception),
            OnFault = fault =>
            {
                Assert.Empty(ended);
                faults.Add(fault);
            },
            OnTrace = traceEvent => traced.Add(traceEvent.Kind),
        });
        using var loop = initializer.Loop;

        var exporter = new ProbeExporter();
        using (exporter.CreateOwnedScreen(new ProbeExporter.Provider(), static _ => { }))
            exporter.Run(0, []);
        pump.RunAll();

        Assert.Same(ProbeExporter.Thrown, Assert.Single(failures));
        Assert.Equal(
            [OahuTraceKind.ScreenOpening, OahuTraceKind.ScreenOpened, OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed],
            traced);
        Assert.Empty(faults);

        // An observer that throws is a fault, in the turn the pump runs.
        var thrown = new ArithmeticException();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new ThrowsAfterFirst(thrown));
        pump.RunAll();
        source.Set(1);
        Assert.Empty(faults);
        pump.RunAll();

        Assert.Same(thrown, Assert.Single(faults));
        Assert.Same(thrown, Assert.Single(ended));
    }

    private static LoopInitializer InBrowser(Func<OahuHostOptions?, BlazorMainThreadHost> createHost) =>
        new(isBrowser: true, isMultithreaded: false, createHost);

    private sealed class ThrowsAfterFirst(Exception thrown) : IObserver<int>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(int value)
        {
            if (value != 0)
                throw thrown;
        }
    }
}
