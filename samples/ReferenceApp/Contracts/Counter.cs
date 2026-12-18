using AdamE.Oahu;

namespace ReferenceApp;

[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();

    void Reset();
}

public sealed class Counter : ICounterViewModel
{
    private const int Initial = 41;
    private readonly StateSource<int> _count = new(Initial);

    public IOahuState<int> Count => _count;

    public void Increment() => _count.Set(_count.Current + 1);

    public void Reset() => _count.Set(Initial);
}
