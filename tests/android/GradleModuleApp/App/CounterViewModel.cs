using AdamE.Oahu;

namespace GradleModuleApp;

/// <summary>The counter, which saves its count with the save it is given.</summary>
public sealed class CounterViewModel(int count, Func<int, CancellationToken, Task> save) : ICounterViewModel
{
    private readonly StateSource<int> _count = new(count);

    public IOahuState<int> Count => _count;

    public void Increment() => _count.Set(_count.Current + 1);

    public Task Save(CancellationToken cancellation) => save(_count.Current, cancellation);
}
