using System.Threading.Tasks;
using AdamE.Oahu;

namespace SwiftPackageApp;

/// <summary>
/// The one screen of the app: a count, a method that the screen calls when it appears, and a method that returns a
/// <see cref="Task"/>, which the screen awaits when it is pulled to refresh, so that the app's build compiles both of
/// its Swift forms.
/// </summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Appeared();

    Task Refresh();
}
