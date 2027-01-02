using System.Runtime.InteropServices.JavaScript;
using AdamE.Oahu;
using AdamE.Oahu.Web.Conformance;
using Probes;

/// <summary>What the page calls of the app's own C#: <c>getAssemblyExports</c> gives it as <c>Conformance</c>.</summary>
internal static partial class Conformance
{
    private static SessionRun? s_session;
    private static ProbeModel? s_probe;
    private static OahuMount? s_probeMount;
    private static int s_calls;

    /// <summary>Runs the probes of the loop and of screen lookup, and answers a line for each.</summary>
    [JSExport]
    internal static Task<string> RunLoopProbes() => LoopProbes.RunAll();

    /// <summary>Mounts the session's view model, which opens the page's model of it, and answers the mount's ID.</summary>
    [JSExport]
    internal static double OpenSession(string session)
    {
        s_session = SessionRun.Open(session);
        return s_session.Mount.Id;
    }

    /// <summary>Makes the session's view-model change of this index.</summary>
    [JSExport]
    internal static void Change(int index) => s_session!.Change(index);

    [JSExport]
    internal static string SessionReport() => s_session!.Report();

    /// <summary>Mounts the probe screen and names it as the page's root.</summary>
    [JSExport]
    internal static void ShowProbe()
    {
        s_probe = new ProbeModel();
        s_probeMount = OahuScreens.Mount<IProbeViewModel>(s_probe);
        OahuScreens.ShowRoot(s_probeMount);
    }

    /// <summary>Closes the probe screen from C#, as an app does.</summary>
    [JSExport]
    internal static void CloseProbe() => s_probeMount!.Dispose();

    [JSExport]
    internal static string ProbeReport() =>
        $"works {string.Join(" ", s_probe!.Works)}, mount {s_probeMount!.State}, open screens {OahuScreens.OpenScreens.Count}";

    /// <summary>Counts the calls the page made, so the page can tell whether the app's C# still runs.</summary>
    [JSExport]
    internal static int Call() => ++s_calls;

    /// <summary>Raises a fault in a delivery turn, a later task of the browser.</summary>
    [JSExport]
    internal static void RaiseFaultInTurn() => Faults.RaiseInTurn();
}
