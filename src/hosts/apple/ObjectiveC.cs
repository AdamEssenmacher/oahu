using System.Runtime.InteropServices;

namespace AdamE.Oahu.Apple;

/// <summary>The Objective-C runtime calls the host makes itself, without a binding.</summary>
/// <remarks>
/// <c>objc_msgSend</c> is not variadic on arm64: a caller must call it through a prototype with the method's exact
/// parameter types, which is what each import below declares. Each of these methods takes only integers and pointers
/// and returns nothing, a pointer or a 64-bit integer, so on arm64 and x86_64 alike the receiver, the selector and the
/// arguments travel in integer registers, in order, the result comes back in the first one, and no structure return is
/// involved.
/// </remarks>
internal static partial class ObjectiveC
{
    private const string Library = "/usr/lib/libobjc.dylib";

    /// <summary>Retains an object and returns it.</summary>
    [LibraryImport(Library, EntryPoint = "objc_retain")]
    internal static partial IntPtr Retain(IntPtr instance);

    /// <summary>Releases an object.</summary>
    [LibraryImport(Library, EntryPoint = "objc_release")]
    internal static partial void Release(IntPtr instance);

    /// <summary>The protocol of the name, or zero if no loaded image declares it.</summary>
    [LibraryImport(Library, EntryPoint = "objc_getProtocol", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Protocol(string name);

    /// <summary>Makes a class adopt a protocol. Returns whether it was added, false if the class adopted it already.</summary>
    [LibraryImport(Library, EntryPoint = "class_addProtocol")]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool AddProtocol(IntPtr cls, IntPtr protocol);

    /// <summary>The class of the name, or zero if no loaded image declares it.</summary>
    [LibraryImport(Library, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Class(string name);

    /// <summary>
    /// Whether the class itself declares that it adopts a protocol. Its superclasses are not read: see
    /// <see cref="AdoptsProtocol"/>.
    /// </summary>
    [LibraryImport(Library, EntryPoint = "class_conformsToProtocol")]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool ConformsToProtocol(IntPtr cls, IntPtr protocol);

    /// <summary>The superclass of a class, or zero for a root class.</summary>
    [LibraryImport(Library, EntryPoint = "class_getSuperclass")]
    internal static partial IntPtr Superclass(IntPtr cls);

    /// <summary>
    /// Whether a class or one of its superclasses adopts a protocol, as Swift's cast to the protocol's type decides.
    /// </summary>
    /// <remarks>
    /// The walk reads the runtime's class data and sends no message, so it runs no <c>+initialize</c> of a class that
    /// turns out not to be a provider, which <c>+conformsToProtocol:</c> would.
    /// </remarks>
    internal static bool AdoptsProtocol(IntPtr cls, IntPtr protocol)
    {
        for (var current = cls; current != IntPtr.Zero; current = Superclass(current))
        {
            if (ConformsToProtocol(current, protocol))
                return true;
        }

        return false;
    }

    /// <summary>The selector of the name, registered once for the process.</summary>
    [LibraryImport(Library, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Selector(string name);

    /// <summary>
    /// <c>- (void)receiveStream:(int32_t)stream bytes:(const void *)bytes length:(NSInteger)length</c>, Swift's
    /// <c>receive(_: Int32, bytes: UnsafeRawPointer?, length: Int)</c>.
    /// </summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial void SendIntPointerLength(IntPtr receiver, IntPtr selector, int value, IntPtr bytes, nint length);

    /// <summary>
    /// A method that takes no argument and returns an object or nothing that is read, such as <c>+alloc</c>,
    /// <c>-init</c>, <c>-viewController</c> or <c>-close</c>.
    /// </summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial IntPtr Send(IntPtr receiver, IntPtr selector);

    /// <summary>A method that takes no argument and returns a 64-bit unsigned integer, such as <c>-contractHash</c>.</summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial ulong SendReturnUInt64(IntPtr receiver, IntPtr selector);

    /// <summary>A method that takes one object and returns one, such as <c>-createScreenWithPort:</c>.</summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial IntPtr SendPointer(IntPtr receiver, IntPtr selector, IntPtr argument);

    /// <summary>A method that takes one object and returns a 64-bit integer, such as <c>+registerScreen:</c>.</summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial long SendPointerReturnInt64(IntPtr receiver, IntPtr selector, IntPtr argument);

    /// <summary>
    /// A method that takes a 64-bit integer and returns nothing, such as <c>+unregisterMount:</c> or <c>-completeCall:</c>.
    /// </summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial void SendInt64(IntPtr receiver, IntPtr selector, long value);
}
