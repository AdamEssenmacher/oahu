using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace AdamE.Oahu.Web;

/// <summary>
/// The port of every screen, as the functions the page calls: <c>getAssemblyExports("AdamE.Oahu.Web")</c> gives them
/// as <c>AdamE.Oahu.Web.OahuPort</c>. Each names its screen by the number the host issued when it opened it.
/// </summary>
/// <remarks>
/// The page's <c>OahuWebHost</c>, of <c>@oahu/runtime</c>, wraps them in one <c>OahuPort</c> object for each screen.
/// A call for a screen that is not open throws into the page, but for <see cref="ReportFault"/>, which ends the app
/// whatever the screen.
/// </remarks>
[SupportedOSPlatform("browser")]
internal static partial class OahuPort
{
    private static WebScreens Screens => OahuScreens.Initializer.Screens;

    /// <summary>Connects the screen's sink, which the page keeps, to its exporter.</summary>
    [JSExport]
    internal static void Connect(int screen) => Screens.Connect(screen);

    [JSExport]
    internal static void Subscribe(int screen, int stream) => Screens.Subscribe(screen, stream);

    [JSExport]
    internal static void Unsubscribe(int screen, int stream) => Screens.Unsubscribe(screen, stream);

    [JSExport]
    internal static void Run(int screen, int member, byte[] argument) => Screens.Run(screen, member, argument);

    /// <returns>True when no completion follows.</returns>
    [JSExport]
    internal static bool RunAwaited(int screen, int member, [JSMarshalAs<JSType.Number>] long call, byte[] argument) =>
        Screens.RunAwaited(screen, member, call, argument);

    [JSExport]
    internal static void Cancel(int screen, [JSMarshalAs<JSType.Number>] long call) => Screens.Cancel(screen, call);

    [JSExport]
    internal static void ReportFault(int screen, string message) => Screens.ReportFault(screen, message);

    /// <summary>Asks for the screen's close, as disposing its mount does. Does nothing for a screen that is not open.</summary>
    [JSExport]
    internal static void Close(int screen) => Screens.RequestClose(screen);
}
