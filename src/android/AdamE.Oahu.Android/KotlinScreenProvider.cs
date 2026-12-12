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

    // The main thread's only. The message and cause of a lookup failure that the loaded class makes permanent, by
    // contract, so a later lookup reports the first one's cause: after a failed static initializer, for one, the JVM
    // reports only that the class could not be initialized. Not the exception itself, which a caller may have added to.
    private static readonly Dictionary<string, (string Message, Exception? Cause)> s_failed =
        new(StringComparer.Ordinal);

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
    /// <exception cref="InvalidOperationException">
    /// The app has no class of that name, or it cannot be loaded, is not a provider, has no public no-argument
    /// constructor, cannot be created with it, or does not give its hash. The inner exception is the Java one, if any:
    /// for a constructor or static initializer that threw, what it threw. A failure that the loaded class makes
    /// permanent is kept: every later lookup for the contract throws a new exception with the same message and inner
    /// exception.
    /// </exception>
    internal static KotlinScreenProvider Find(Context context, string contractName)
    {
        if (s_found.TryGetValue(contractName, out var found))
            return found;
        // A new exception for each caller, so that none shares another's stack trace or what it added.
        if (s_failed.TryGetValue(contractName, out var failed))
            throw new InvalidOperationException(failed.Message, failed.Cause);

        var className = ClassNameFor(contractName);
        found = Create(context, contractName, className);
        s_found.Add(contractName, found);
        return found;
    }

    // Each step that can fail names the contract and the class, with the Java exception as the inner one, so a
    // provider that is packaged but cannot be loaded, linked or created is reported as the lookup's failure.
    //
    // A failure is kept only when the loaded class itself makes it permanent, because its static initialization
    // failed or it is not a provider, has no public no-argument constructor, is abstract or is not public; every other
    // failure is retried on the next lookup, including a missing class or a missing class it needs, which an on-demand
    // feature module can still add to the application's class loader. A NoClassDefFoundError cannot tell a class that
    // is not installed yet from one whose initialization failed earlier, so it is not kept: only an
    // ExceptionInInitializerError that this lookup caught is. The thread and the loop are checked before any lookup,
    // so no kept failure comes from them.
    private static KotlinScreenProvider Create(Context context, string contractName, string className)
    {
        string Says(string what) =>
            $"Contract {contractName} has no usable screen provider: the class {className} {what}";

        InvalidOperationException Fail(string what, Exception? cause = null) => new(Says(what), cause);

        InvalidOperationException Keep(string what, Exception? cause = null)
        {
            s_failed[contractName] = (Says(what), cause);
            return Fail(what, cause);
        }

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
        catch (Java.Lang.LinkageError failure)
        {
            throw Fail("could not be loaded. A library it needs, such as Oahu's Compose library, may not be packaged " +
                "with the app.", failure);
        }
        catch (Exception failure)
        {
            throw Fail("could not be loaded.", failure);
        }

        using (type)
        {
            bool isProvider;
            try
            {
                isProvider = JniEnvironment.Types.IsAssignableFrom(type.PeerReference, Abi.Provider.PeerReference);
            }
            catch (Exception failure)
            {
                throw Fail("could not be checked: the OahuScreenProvider interface could not be loaded. Oahu's Compose " +
                    "library may not be packaged with the app.", failure);
            }

            if (!isProvider)
                throw Keep("is not an OahuScreenProvider.");

            // Through Java reflection, which finds only the class's own public constructor. A JNI lookup of
            // <init>()V would also find a superclass's, such as Object's, and create the provider uninitialized.
            Java.Lang.Reflect.Constructor constructor;
            try
            {
                constructor = type.GetConstructor()!;
            }
            catch (Java.Lang.NoSuchMethodException failure)
            {
                throw Keep("has no public no-argument constructor.", failure);
            }
            catch (Exception failure)
            {
                throw Fail("could not be searched for its public no-argument constructor.", failure);
            }

            JniObjectReference local;
            using (constructor)
            {
                try
                {
                    using var instance = constructor.NewInstance()!;
                    local = instance.PeerReference.NewLocalRef();
                }
                catch (Java.Lang.Reflect.InvocationTargetException failure)
                {
                    // The constructor's own code threw: what it threw is the cause.
                    throw Fail("threw from its constructor.", (Exception?)failure.Cause ?? failure);
                }
                catch (Java.Lang.ExceptionInInitializerError failure)
                {
                    throw Keep("failed in its static initialization.", (Exception?)failure.Cause ?? failure);
                }
                catch (Java.Lang.LinkageError failure)
                {
                    // Such as NoClassDefFoundError: a class it needs is missing, or something other than this lookup
                    // first initialized the class and that failed. Not kept, since the two cannot be told apart.
                    throw Fail("could not be linked or initialized.", failure);
                }
                catch (Java.Lang.InstantiationException failure)
                {
                    throw Keep("could not be created: it is abstract.", failure);
                }
                catch (Java.Lang.IllegalAccessException failure)
                {
                    throw Keep("could not be created: the class is not public.", failure);
                }
                catch (Exception failure)
                {
                    throw Fail("could not be created with its public no-argument constructor.", failure);
                }
            }

            try
            {
                long hash;
                try
                {
                    hash = JniEnvironment.InstanceMethods.CallLongMethod(local, Abi.GetContractHash);
                }
                catch (Exception failure)
                {
                    throw Fail("did not give its contract hash.", failure);
                }

                return new KotlinScreenProvider(className, local.NewGlobalRef(), unchecked((ulong)hash));
            }
            finally
            {
                JniObjectReference.Dispose(ref local);
            }
        }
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

    // First reached after a provider class has loaded, inside the lookup, which wraps a failure of this type's
    // initialization, such as an app without the Compose library, in its own exception. A failed initialization stays
    // failed, so every later lookup reports it the same way.
    private static class Abi
    {
        internal static readonly JniType Provider = new("com/adamessenmacher/oahu/compose/abi/OahuScreenProvider");
        internal static readonly JniMethodInfo GetContractHash = Provider.GetInstanceMethod("getContractHash", "()J");
        internal static readonly JniMethodInfo CreateScreen = Provider.GetInstanceMethod(
            "createScreen",
            "(Landroid/content/Context;Lcom/adamessenmacher/oahu/abi/OahuPort;)Lcom/adamessenmacher/oahu/compose/abi/OahuScreenHandle;");
    }
}
