using AdamE.Oahu;

namespace AppExtensionApp;

/// <summary>The extension's one screen: a count.</summary>
[OahuContract]
public interface IShareViewModel
{
    IOahuState<int> Count { get; }
}
