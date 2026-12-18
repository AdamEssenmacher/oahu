using AdamE.Oahu;

namespace ReferenceApp;

[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();

    void Reset();
}
