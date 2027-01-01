using System.Runtime.InteropServices;
using AdamE.Oahu.Apple;
using CoreFoundation;
using Foundation;
using ObjCRuntime;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>The Swift fixture <c>OAHUSmokeFixture</c>, reached by name through the Objective-C runtime.</summary>
/// <remarks>
/// Each import is <c>objc_msgSend</c> with the exact prototype of the methods it calls, as arm64 requires: integers,
/// pointers, a Swift <c>Bool</c> as one byte, and a pointer or a <c>Bool</c> returned.
/// </remarks>
internal sealed partial class Fixture : IDisposable
{
    private const string ObjC = "/usr/lib/libobjc.dylib";

    private static readonly IntPtr FixtureClass = Class.GetHandle("OAHUSmokeFixture");

    private IntPtr _handle;

    private Fixture(IntPtr handle) => _handle = handle;

    /// <summary>A fixture over the port, which it holds weakly.</summary>
    internal static Fixture Create(AppleExporterPort port)
    {
        if (FixtureClass == IntPtr.Zero)
            throw new InvalidOperationException("The app has no OAHUSmokeFixture class: the fixture framework was not loaded.");
        var allocated = Send(FixtureClass, Selector.GetHandle("alloc"));
        return new Fixture(SendPointer(allocated, Selector.GetHandle("initWithPort:"), port.Handle));
    }

    /// <summary>The fixture's log since the last call, one entry per line.</summary>
    internal static List<string> TakeLog()
    {
        var text = CFString.FromHandle(Send(FixtureClass, Selector.GetHandle("takeLog"))) ?? "";
        return text.Length == 0 ? [] : [.. text.Split('\n')];
    }

    /// <summary>Whether Swift sees the object as an <c>OahuPort</c>, by a cast and by <c>conformsToProtocol:</c>.</summary>
    internal static bool ConformsToPort(NSObject candidate) =>
        SendPointerReturnBool(FixtureClass, Selector.GetHandle("conformsToPort:"), candidate.Handle) != 0;

    internal bool HasPort => SendReturnBool(_handle, Selector.GetHandle("hasPort")) != 0;

    internal void Connect() => SendVoid(_handle, Selector.GetHandle("connect"));

    internal void DropConnection() => SendVoid(_handle, Selector.GetHandle("dropConnection"));

    internal void OpenInt(int stream) => SendInt(_handle, Selector.GetHandle("openInt:"), stream);

    internal void OpenInt(int stream, int member, int when, int run) =>
        SendInt4(_handle, Selector.GetHandle("openInt:member:when:run:"), stream, member, when, run);

    internal void OpenString(int stream) => SendInt(_handle, Selector.GetHandle("openString:"), stream);

    internal void OpenEvent(int stream) => SendInt(_handle, Selector.GetHandle("openEvent:"), stream);

    internal void RunInt(int member, int value) => SendInt2(_handle, Selector.GetHandle("runInt:value:"), member, value);

    internal void RunEmpty(int member) => SendInt(_handle, Selector.GetHandle("runEmpty:"), member);

    internal void RunAwaitedEmpty(int member) => SendInt(_handle, Selector.GetHandle("runAwaitedEmpty:"), member);

    internal void RunRawAwaited(int member, long call, bool nullBytes, nint length) =>
        SendIntInt64BoolLength(
            _handle, Selector.GetHandle("runRawAwaited:call:nullBytes:length:"), member, call, nullBytes ? (byte)1 : (byte)0, length);

    internal void Unsubscribe(int stream) => SendInt(_handle, Selector.GetHandle("unsubscribe:"), stream);

    internal void RunRaw(int member, bool nullBytes, nint length) =>
        SendIntBoolLength(_handle, Selector.GetHandle("runRaw:nullBytes:length:"), member, nullBytes ? (byte)1 : (byte)0, length);

    internal void ConnectRecordingSink() => SendVoid(_handle, Selector.GetHandle("connectRecordingSink"));

    internal void SubscribeRaw(int stream) => SendInt(_handle, Selector.GetHandle("subscribeRaw:"), stream);

    internal void ReportFault(string message) => SendString(Selector.GetHandle("reportFault:"), message);

    internal void ReportFaultOffMain(string message) => SendString(Selector.GetHandle("reportFaultOffMain:"), message);

    internal void KeepPortStrongly() => SendVoid(_handle, Selector.GetHandle("keepPortStrongly"));

    internal void CallKeptPort() => SendVoid(_handle, Selector.GetHandle("callKeptPort"));

    internal void ConnectLoggingCancels() => SendVoid(_handle, Selector.GetHandle("connectLoggingCancels"));

    internal void RunAwaitedKept(int member) => SendInt(_handle, Selector.GetHandle("runAwaitedKept:"), member);

    internal void CancelKeptCall() => SendVoid(_handle, Selector.GetHandle("cancelKeptCall"));

    internal void CancelRaw(long call) => SendInt64(_handle, Selector.GetHandle("cancelRaw:"), call);

    internal void ConnectStoppingProcess() => SendVoid(_handle, Selector.GetHandle("connectStoppingProcess"));

    internal void OpenRows(int stream) => SendInt(_handle, Selector.GetHandle("openRows:"), stream);

    internal void LogRows() => SendVoid(_handle, Selector.GetHandle("logRows"));

    public void Dispose()
    {
        var handle = _handle;
        _handle = IntPtr.Zero;
        if (handle != IntPtr.Zero)
            Release(handle);
    }

    private void SendString(IntPtr selector, string message)
    {
        using var text = new Foundation.NSString(message);
        SendPointerVoid(_handle, selector, text.Handle);
    }

    [LibraryImport(ObjC, EntryPoint = "objc_release")]
    private static partial void Release(IntPtr instance);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr Send(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPointer(IntPtr receiver, IntPtr selector, IntPtr argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial byte SendReturnBool(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial byte SendPointerReturnBool(IntPtr receiver, IntPtr selector, IntPtr argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendVoid(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendPointerVoid(IntPtr receiver, IntPtr selector, IntPtr argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendInt(IntPtr receiver, IntPtr selector, int value);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendInt64(IntPtr receiver, IntPtr selector, long value);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendInt2(IntPtr receiver, IntPtr selector, int first, int second);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendInt4(IntPtr receiver, IntPtr selector, int first, int second, int third, int fourth);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendIntBoolLength(IntPtr receiver, IntPtr selector, int value, byte flag, nint length);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendIntInt64BoolLength(
        IntPtr receiver, IntPtr selector, int value, long call, byte flag, nint length);
}
