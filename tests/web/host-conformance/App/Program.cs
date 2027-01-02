using System.Runtime.Versioning;
using AdamE.Oahu;
using AdamE.Oahu.Web.Conformance;

[assembly: SupportedOSPlatform("browser")]

// "?fault" gives the host an OnFault. Any other query starts it with its defaults. The page then calls the functions
// of Conformance: Main returns, and the runtime stays.
Startup.ContextBefore = SynchronizationContext.Current;
try
{
    Startup.OpenScreensBefore = OahuScreens.OpenScreens.Count;
    if (Page.Query() == "?fault")
        OahuScreens.Initialize(new OahuHostOptions { OnFault = Faults.Record });
    else
        OahuScreens.Initialize();
}
catch (Exception exception)
{
    Startup.Failure = exception;
}

Startup.ContextAfter = SynchronizationContext.Current;
