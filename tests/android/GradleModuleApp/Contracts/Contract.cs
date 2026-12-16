using AdamE.Oahu;

namespace GradleModuleApp;

/// <summary>The one screen of the app: a count, and a method that the screen calls when it is tapped.</summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();
}
