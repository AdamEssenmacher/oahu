namespace AdamE.Oahu.Apple;

/// <summary>
/// The provider class name the host looks up for a contract, and the message of each lookup failure, built from the
/// contract's native name so that every message names the contract and the class alike.
/// </summary>
internal static class ScreenProviderMessages
{
    /// <summary>The Objective-C class name of the provider generated for a contract's native name.</summary>
    internal static string ClassName(string contractName) => "OAHU" + contractName + "ScreenProvider";

    /// <summary>No loaded image declares the provider's class.</summary>
    internal static string Missing(string contractName) =>
        $"Contract {contractName} has no screen provider in the app: the class {ClassName(contractName)} was not " +
        "found. The app's Swift package for its native screens was probably not generated, or not built into the app.";

    /// <summary>The app has no <c>OAHUScreenProvider</c> protocol to check the class against.</summary>
    internal static string NoProtocol(string contractName) =>
        Unusable(contractName, "could not be checked, because the OAHUScreenProvider protocol is not in the app. " +
            "Oahu's SwiftUI library may not be built into the app.");

    /// <summary>Neither the class nor a superclass adopts <c>OAHUScreenProvider</c>.</summary>
    internal static string NotProvider(string contractName) => Unusable(contractName, "is not an OAHUScreenProvider.");

    /// <summary>The class's <c>init</c> returned nil.</summary>
    internal static string NilInstance(string contractName) => Unusable(contractName, "returned nil from init.");

    /// <summary>The provider's <c>createScreenWithPort:</c> returned nil.</summary>
    internal static string NilScreen(string contractName) =>
        Unusable(contractName, "returned no screen from createScreenWithPort:.");

    private static string Unusable(string contractName, string what) =>
        $"Contract {contractName} has no usable screen provider: the class {ClassName(contractName)} {what}";
}
