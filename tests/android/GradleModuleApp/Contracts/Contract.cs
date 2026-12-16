using System.Threading;
using System.Threading.Tasks;
using AdamE.Oahu;

namespace GradleModuleApp;

/// <summary>
/// The one screen of the app: a count, a method that the screen calls when it is tapped, and one that saves the count,
/// which the screen awaits for each count it shows.
/// </summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();

    /// <summary>Saves the current count. A save the screen no longer waits for sees its token cancelled.</summary>
    Task Save(CancellationToken cancellation);
}
