using AdamE.Oahu.Hosting;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>The test loop traces every screen of its loop, and lists the screens whose close has not finished.</summary>
public sealed class OahuTestLoopTraceTests
{
    private const string Contract = ChildExporter.ContractNativeName;

    [Fact]
    public void TakeTrace_returns_the_events_since_the_last_call_and_OpenScreens_lists_the_open_mounts()
    {
        using var test = new OahuTestLoop();
        Assert.Empty(test.TakeTrace());

        var mount = test.Mount<IChild>(new Child());

        Assert.Equal(
            [(OahuTraceKind.ScreenOpening, (long?)null), (OahuTraceKind.ScreenOpened, null)],
            test.TakeTrace().Select(traced => (traced.Kind, traced.MountId)));
        Assert.Empty(test.TakeTrace());
        var open = Assert.Single(test.OpenScreens);
        Assert.Equal(new OahuOpenScreen(Contract, open.ScreenId, mount.Id, OahuScreenState.Open), open);

        mount.Dispose();

        var closed = test.TakeTrace();
        Assert.Equal(
            [OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed], closed.Select(traced => traced.Kind));
        Assert.All(closed, traced =>
        {
            Assert.Equal(Contract, traced.ContractName);
            Assert.Equal(open.ScreenId, traced.ScreenId);
            Assert.Equal(mount.Id, traced.MountId);
        });
        Assert.Empty(test.OpenScreens);
        test.Finish();
    }

    [Fact]
    public void A_close_requested_in_a_native_call_is_listed_until_the_close_runs()
    {
        using var test = new OahuTestLoop();
        var mount = test.Mount<IChild>(new Child());
        test.TakeTrace();
        OahuScreenState? inside = null;

        test.Run(() =>
        {
            test.RunAsNativeCall(mount.Dispose);
            inside = Assert.Single(test.OpenScreens).State;
        });

        Assert.Equal(OahuScreenState.CloseRequested, inside);
        Assert.Empty(test.OpenScreens);
        Assert.Equal(
            [OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed], test.TakeTrace().Select(traced => traced.Kind));
        test.Finish();
    }
}
