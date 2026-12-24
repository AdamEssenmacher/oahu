using System.Runtime.InteropServices.JavaScript;

namespace AdamE.Oahu.Blazor.Conformance;

/// <summary>The functions of wwwroot/page.js.</summary>
internal static partial class Page
{
    [JSImport("globalThis.conformance.query")]
    internal static partial string Query();

    [JSImport("globalThis.conformance.setText")]
    internal static partial void SetText(string id, string text);

    [JSImport("globalThis.conformance.keepCallback")]
    internal static partial void KeepCallback([JSMarshalAs<JSType.Function>] Action callback);

    [JSImport("globalThis.conformance.turn")]
    internal static partial Task<string> Turn(
        [JSMarshalAs<JSType.Function>] Action change,
        [JSMarshalAs<JSType.Function<JSType.Number>>] Func<int> heard);
}
