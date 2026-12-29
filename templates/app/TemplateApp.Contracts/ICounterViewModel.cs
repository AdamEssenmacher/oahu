using AdamE.Oahu;

namespace @TemplateApp;

[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();
    void Reset();
}
