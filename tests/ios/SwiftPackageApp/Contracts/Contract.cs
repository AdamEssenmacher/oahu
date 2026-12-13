using AdamE.Oahu;

namespace SwiftPackageApp;

/// <summary>The one screen of the app: a count, and a method that the screen calls when it appears.</summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Appeared();
}
