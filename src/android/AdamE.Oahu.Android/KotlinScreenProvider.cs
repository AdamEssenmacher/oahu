using Android.Content;
using Java.Interop;

namespace AdamE.Oahu.Android;

/// <summary>
/// A contract's generated Kotlin screen provider, found by its class name and called by JNI name. Nothing of it is
/// bound: the host only calls it, so it needs no managed type, and the trimmer has nothing to keep for it.
/// </summary>
/// <remarks>
/// A provider holds no state, so one instance serves every screen of its contract, and its hash, a constant, is read
/// once. Both are kept for the life of the process. Every member runs on the main thread, as the provider requires.
/// </remarks>
internal sealed class KotlinScreenProvider
{
    private const string Package = "com.adamessenmacher.oahu.screens.";

    // The main thread's only.
    private static readonly Dictionary<string, KotlinScreenProvider> s_found = new(StringComparer.Ordinal);

    // A global reference, kept for the life of the process.
    private readonly JniObjectReference _instance;

    private KotlinScreenProvider(string className, JniObjectReference instance, ulong contractHash)
    {
        ClassName = className;
        _instance = instance;
        ContractHash = contractHash;
    }

    /// <summary>The provider's Java class name.</summary>
    internal string ClassName { get; }

    /// <summary>The contract hash the provider was generated for, as its 64 bits.</summary>
    internal ulong ContractHash { get; }

    /// <summary>The class name of the provider generated for a contract's native name.</summary>
    internal static string ClassNameFor(string contractName) => Package + contractName + "ScreenProvider";

    /// <summary>
    /// The provider for the contract, loaded by the application's class loader and created with its no-argument
    /// constructor the first time.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app has no class of that name, or it is not a provider.</exception>
    internal static KotlinScreenProvider Find(Context context, string contractName)
    {
        if (s_found.TryGetValue(contractName, out var found))
            return found;

        var className = ClassNameFor(contractName);
        var loader = (context.ApplicationContext ?? context).ClassLoader
            ?? throw new InvalidOperationException("The application has no class loader.");
        Java.Lang.Class type;
        try
        {
            type = loader.LoadClass(className)!;
        }
        catch (Java.Lang.ClassNotFoundException missing)
        {
            throw new InvalidOperationException(
                $"Contract {contractName} has no screen provider in the app: the class {className} was not found. " +
                "The app's Gradle module for its native screens was probably not generated, or not packaged with the app.",
                missing);
        }

        using (type)
        {
            if (!JniEnvironment.Types.IsAssignableFrom(type.PeerReference, Abi.Provider.PeerReference))
            {
                throw new InvalidOperationException(
                    $"The class {className} for contract {contractName} is not an OahuScreenProvider.");
            }

            var constructor = JniEnvironment.InstanceMethods.GetMethodID(type.PeerReference, "<init>", "()V");
            var local = JniEnvironment.Object.NewObject(type.PeerReference, constructor);
            try
            {
                var hash = JniEnvironment.InstanceMethods.CallLongMethod(local, Abi.GetContractHash);
                found = new KotlinScreenProvider(className, local.NewGlobalRef(), unchecked((ulong)hash));
            }
            finally
            {
                JniObjectReference.Dispose(ref local);
            }
        }

        s_found.Add(contractName, found);
        return found;
    }

    /// <summary>Calls the provider's <c>createScreen</c>, and returns a global reference to the handle.</summary>
    /// <remarks>What the provider throws comes out here as a managed exception: nothing is left to release.</remarks>
    /// <exception cref="InvalidOperationException">The provider returned null.</exception>
    internal unsafe JniObjectReference CreateScreen(Context context, AndroidExporterPort port)
    {
        var arguments = stackalloc JniArgumentValue[2];
        arguments[0] = new JniArgumentValue(context.PeerReference);
        arguments[1] = new JniArgumentValue(port.PeerReference);
        var local = JniEnvironment.InstanceMethods.CallObjectMethod(_instance, Abi.CreateScreen, arguments);
        GC.KeepAlive(context);
        GC.KeepAlive(port);
        if (!local.IsValid)
            throw new InvalidOperationException($"The screen provider {ClassName} returned no screen.");

        try
        {
            return local.NewGlobalRef();
        }
        finally
        {
            JniObjectReference.Dispose(ref local);
        }
    }

    // Reached only once a provider class has loaded, so an app without the Compose library fails at the lookup, with
    // the lookup's message, rather than in this type's initialization.
    private static class Abi
    {
        internal static readonly JniType Provider = new("com/adamessenmacher/oahu/compose/abi/OahuScreenProvider");
        internal static readonly JniMethodInfo GetContractHash = Provider.GetInstanceMethod("getContractHash", "()J");
        internal static readonly JniMethodInfo CreateScreen = Provider.GetInstanceMethod(
            "createScreen",
            "(Landroid/content/Context;Lcom/adamessenmacher/oahu/abi/OahuPort;)Lcom/adamessenmacher/oahu/compose/abi/OahuScreenHandle;");
    }
}
