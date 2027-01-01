using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

public static partial class OahuScreens
{
    /// <summary>
    /// The screens this host opened whose close has not finished, in the order they opened: to find a screen that was
    /// never closed. Empty before <see cref="Initialize()"/>.
    /// </summary>
    /// <remarks>
    /// A copy, made at the call, as <see cref="OahuLoop.OpenScreens"/> describes. A screen stays listed while its close
    /// waits for a later pass and while it runs, with a state that says which.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The caller is not on the main thread.</exception>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens
    {
        get
        {
            CheckMainThread();
            return s_loop?.OpenScreens ?? [];
        }
    }
}
