using System.Runtime.InteropServices;

namespace AdamE.Oahu.iOS;

/// <summary>The Objective-C runtime calls the host makes itself, without a binding.</summary>
/// <remarks>
/// <c>objc_msgSend</c> is not variadic on arm64: a caller must call it through a prototype with the method's exact
/// parameter types, which is what each import below declares. Each of these methods returns <c>void</c> and takes
/// only integers and pointers, so on arm64 and x86_64 alike the receiver, the selector and the arguments travel in
/// integer registers, in order, and no structure return is involved.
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

    /// <summary>The selector of the name, registered once for the process.</summary>
    [LibraryImport(Library, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr Selector(string name);

    /// <summary>
    /// <c>- (void)receiveStream:(int32_t)stream bytes:(const void *)bytes length:(NSInteger)length</c>, Swift's
    /// <c>receive(_: Int32, bytes: UnsafeRawPointer?, length: Int)</c>.
    /// </summary>
    [LibraryImport(Library, EntryPoint = "objc_msgSend")]
    internal static partial void SendIntPointerLength(IntPtr receiver, IntPtr selector, int value, IntPtr bytes, nint length);
}
