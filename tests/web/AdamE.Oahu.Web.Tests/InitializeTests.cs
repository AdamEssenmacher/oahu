using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Web.Tests;

/// <summary>
/// The rules of <see cref="OahuScreens.Initialize()"/>. It throws on desktop .NET, so the rules that follow its runtime
/// checks are tested on an initializer that is told it runs in a browser.
/// </summary>
public sealed class InitializeTests
{
    [Fact]
    public void Outside_a_browser_the_host_throws_and_lists_no_screen()
    {
        var thrown = Assert.Throws<PlatformNotSupportedException>(static () => OahuScreens.Initialize());
        Assert.Contains("runs only in a browser", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("Its view model is tested with OahuTestLoop.", thrown.Message, StringComparison.Ordinal);
        Assert.Throws<PlatformNotSupportedException>(static () => OahuScreens.Initialize(new OahuHostOptions()));
        Assert.Throws<ArgumentNullException>(static () => OahuScreens.Initialize(null!));
        Assert.Throws<PlatformNotSupportedException>(
            static () => OahuScreens.Mount<ICounterViewModel>(new Counter()));
        Assert.Throws<ArgumentNullException>(static () => OahuScreens.Mount<ICounterViewModel>((Counter)null!));
        Assert.Throws<ArgumentNullException>(static () => OahuScreens.ShowRoot(null!));
        Assert.Empty(OahuScreens.OpenScreens);
    }

    [Fact]
    public void Outside_a_browser_ShowRoot_throws_for_a_mount_as_the_other_members_do()
    {
        // A mount of a host that is told it runs in a browser: the app's own host, on desktop .NET, has no page.
        var page = new FakePage();
        var initializer = new LoopInitializer(isBrowser: true, isMultithreaded: false, new ManualPump().CreateHost, page);
        page.Port = initializer.Screens;
        using var mount = initializer.Screens.Mount<ICounterViewModel>(new Counter(), null);
        using var loop = initializer.Loop;

        var thrown = Assert.Throws<PlatformNotSupportedException>(() => OahuScreens.ShowRoot(mount));

        Assert.Contains("runs only in a browser", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void On_a_multithreaded_browser_runtime_it_throws_and_creates_no_loop()
    {
        var initializer = new LoopInitializer(
            isBrowser: true, isMultithreaded: true, new ManualPump().CreateHost, new FakePage());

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
        var initializer = InBrowser((options, page) =>
        {
            hosts++;
            return pump.CreateHost(options, page);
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
    public void The_first_mount_creates_the_loop()
    {
        var page = new FakePage();
        var initializer = new LoopInitializer(isBrowser: true, isMultithreaded: false, new ManualPump().CreateHost, page);
        page.Port = initializer.Screens;
        Assert.Null(initializer.Loop);

        using var mount = initializer.Screens.Mount<ICounterViewModel>(new Counter(), null);

        using var loop = initializer.Loop;
        Assert.NotNull(loop);
        Assert.Equal(1, mount.Id);
    }

    private static LoopInitializer InBrowser(Func<OahuHostOptions?, IOahuPage, WebMainThreadHost> createHost) =>
        new(isBrowser: true, isMultithreaded: false, createHost, new FakePage());
}
