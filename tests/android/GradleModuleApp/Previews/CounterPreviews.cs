using AdamE.Oahu;
using AdamE.Oahu.Testing;

namespace GradleModuleApp.Previews;

/// <summary>A counter for a preview, whose save ends at once.</summary>
public sealed class PreviewCounter(int count) : ICounterViewModel
{
    private readonly StateSource<int> _count = new(count);

    public IOahuState<int> Count => _count;

    public void Increment() => _count.Set(_count.Current + 1);

    public Task Save(CancellationToken cancellation) => Task.CompletedTask;
}

/// <summary>The counter's previews, which the build captures and the generator writes a Compose catalog of.</summary>
public static class CounterPreviews
{
    [OahuPreview("counter-three", Title = "Three")]
    public static ICounterViewModel Three() => new PreviewCounter(3);
}
