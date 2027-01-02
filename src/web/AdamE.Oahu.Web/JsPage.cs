using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace AdamE.Oahu.Web;

/// <summary>
/// The page, through the functions it registered with the .NET runtime as the module <c>oahu</c>:
/// <c>runtime.setModuleImports("oahu", …)</c>, which <c>OahuWebHost.start</c> of <c>@oahu/runtime</c> calls.
/// </summary>
/// <remarks>
/// A mount's ID and a call's id are whole numbers that a JavaScript number holds exactly: the page issues the first,
/// counting from 1, and the runtime's connection the second, the same way.
/// </remarks>
[SupportedOSPlatform("browser")]
internal sealed partial class JsPage : IOahuPage
{
    public string? ContractHash(string contract) => JsContractHash(contract);

    public void Open(int screen, string contract) => JsOpen(screen, contract);

    public void Close(int screen) => JsClose(screen);

    public long Register(int screen) => JsRegister(screen);

    public void Unregister(long mount) => JsUnregister(mount);

    public void ShowRoot(long mount) => JsShowRoot(mount);

    // The marshaller takes a Span, which the page only reads, and copies, before the call returns.
    public void Receive(int screen, int stream, ReadOnlySpan<byte> message) =>
        JsReceive(screen, stream, MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(message), message.Length));

    public void Complete(int screen, long call) => JsComplete(screen, call);

    public void End() => JsEnd();

    [JSImport("contractHash", "oahu")]
    private static partial string? JsContractHash(string contract);

    [JSImport("open", "oahu")]
    private static partial void JsOpen(int screen, string contract);

    [JSImport("close", "oahu")]
    private static partial void JsClose(int screen);

    [JSImport("register", "oahu")]
    [return: JSMarshalAs<JSType.Number>]
    private static partial long JsRegister(int screen);

    [JSImport("unregister", "oahu")]
    private static partial void JsUnregister([JSMarshalAs<JSType.Number>] long mount);

    [JSImport("showRoot", "oahu")]
    private static partial void JsShowRoot([JSMarshalAs<JSType.Number>] long mount);

    [JSImport("receive", "oahu")]
    private static partial void JsReceive(int screen, int stream, [JSMarshalAs<JSType.MemoryView>] Span<byte> message);

    [JSImport("complete", "oahu")]
    private static partial void JsComplete(int screen, [JSMarshalAs<JSType.Number>] long call);

    [JSImport("end", "oahu")]
    private static partial void JsEnd();
}
