using AdamE.Oahu;

namespace FirstTerminal;

[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();
    void Reset();
}

public sealed class Counter : ICounterViewModel
{
    private readonly StateSource<int> _count = new(41);

    public IOahuState<int> Count => _count;

    public void Increment() => _count.Set(_count.Current + 1);

    public void Reset() => _count.Set(41);
}
