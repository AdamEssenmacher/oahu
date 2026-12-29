using AdamE.Oahu.Testing;
using Xunit;

namespace @TemplateApp;

public sealed class CounterTests
{
    [Fact]
    public void ScreenObservesIncrementAndReset()
    {
        using var loop = new OahuTestLoop();
        using var screen = loop.Open<ICounterViewModel>(new CounterViewModel());
        Assert.Equal(41, screen.Model.Count.Current);
        loop.Run(() => screen.Model.Increment());
        Assert.Equal(42, screen.Model.Count.Current);
        loop.Run(() => screen.Model.Reset());
        Assert.Equal(41, screen.Model.Count.Current);
        screen.Close();
        loop.Finish();
    }

    [Fact]
    public void PreviewShowsTheIncrementedCount()
    {
        using var loop = new OahuTestLoop();
        using var screen = loop.Open(CounterPreviews.Incremented());
        Assert.Equal(42, screen.Model.Count.Current);
        screen.Close();
        loop.Finish();
    }
}
