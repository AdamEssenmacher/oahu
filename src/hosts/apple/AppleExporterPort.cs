using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AdamE.Oahu.Hosting;
using Foundation;
using ObjCRuntime;

namespace AdamE.Oahu.Apple;

/// <summary>The Objective-C port for one screen, Swift's <c>OAHUPort</c>. The host owns it until the native screen closes.</summary>
/// <remarks>
/// <para>
/// The exporter reports a broken rule, such as a null sink or an argument whose length the port's contract forbids,
/// through its loop and returns. A failure that reaches a catch here is the bridge's own: <see cref="Fail"/> reports it
/// through the same loop and then ends the process, because an exception must not cross into Objective-C.
/// </para>
/// <para>
/// The Swift connection holds the port weakly and its sink is the connection, which the port holds by a raw retain
/// from <c>connectSink:</c> until <see cref="NSObject.Dispose()"/>. Disposing the port disposes the exporter first,
/// so nothing is delivered after, then releases the sink, then the port's own Objective-C object.
/// </para>
/// <para>
/// A fault ends the process, so what the port holds after one, such as a sink the exporter refused, is not specified.
/// </para>
/// <para>
/// Swift sees the class adopt <c>OAHUPort</c>, so <c>conformsToProtocol:</c> and <c>as? OahuPort</c> succeed on it.
/// The protocol is Swift's, declared in the Swift runtime's framework, so the class adopts it when the type is first
/// used, through the Objective-C runtime, rather than at registration, where the registrar would need its declaration.
/// </para>
/// </remarks>
[Register("OAHUExporterPort")]
internal sealed class AppleExporterPort : NSObject
{
    internal const string DisposedMessage =
        "The " + ApplePlatform.Name + " port was called after its host disposed it. The host owns the port until the native screen closes.";

    // Null only in a peer the runtime made for a call after Dispose.
    private readonly OahuExporter? _exporter;

    // The sink of the first connect, held until Dispose. The main thread's only.
    private NativeSink? _sink;

    // Set by Dispose. A native caller that kept the Objective-C object can reach this same peer after Dispose, not
    // only a new one that the runtime made.
    private volatile bool _disposed;

    // Runs before any instance exists, also one the runtime makes for a native call. Without the Swift runtime loaded
    // there is no protocol to adopt, and no Swift code to check for it.
    static AppleExporterPort()
    {
        var protocol = ObjectiveC.Protocol("OAHUPort");
        if (protocol != IntPtr.Zero)
            ObjectiveC.AddProtocol(Class.GetHandle("OAHUExporterPort"), protocol);
    }

    public AppleExporterPort(OahuExporter exporter) => _exporter = exporter;

    // A native caller that kept the port after Dispose can still call it. If the runtime makes a new peer for that
    // call, it needs this constructor, without which it throws across into Objective-C; with it, the call ends the app
    // with Oahu's message.
    private AppleExporterPort(NativeHandle handle)
        : base(handle)
    {
    }

    /// <summary>Whether the port still holds its sink. For tests.</summary>
    internal bool HoldsSink => _sink is { IsRetained: true };

    // The disposed exporter's loop is out of reach, so the call ends the app here, with no fault sink.
    private OahuExporter Exporter => _exporter is { } exporter && !_disposed ? exporter : EndAfterDispose(null);

    [Export("connectSink:")]
    public void Connect(IntPtr sink)
    {
        try
        {
            var exporter = Exporter;
            if (sink == IntPtr.Zero)
            {
                // A null sink stays null, so the exporter reports it with its own diagnostic.
                exporter.Connect(null!);
                return;
            }

            var native = new NativeSink(sink);
            try
            {
                exporter.Connect(native);
            }
            finally
            {
                // A screen has one sink: the exporter refuses a second as a fault, and its retain goes at once.
                if (_sink is null)
                    _sink = native;
                else
                    native.Dispose();
            }
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    [Export("subscribeStream:")]
    public void Subscribe(int stream)
    {
        try
        {
            Exporter.Subscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    [Export("unsubscribeStream:")]
    public void Unsubscribe(int stream)
    {
        try
        {
            Exporter.Unsubscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    /// <remarks>
    /// The bytes are read during the call only. A length the port's contract forbids is reported as a fault, as the
    /// Android port reports a null argument buffer, and the member does not run.
    /// </remarks>
    [Export("runMember:bytes:length:")]
    public void Run(int member, IntPtr bytes, nint length)
    {
        try
        {
            var exporter = Exporter;
            if (TryArgument(exporter, member, bytes, length, out var argument))
                exporter.Run(member, argument);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    /// <remarks>
    /// Runs the member as <see cref="Run"/> does, with <see cref="OahuExporter.RunAwaited"/>, and returns its answer as
    /// an Objective-C <c>BOOL</c>: <see langword="true"/> when no completion follows, <see langword="false"/> when the
    /// sink's <c>completeCall:</c> follows with <paramref name="call"/>. A length the port's contract forbids is a fault,
    /// as for <see cref="Run"/>, and the member does not run; the port then returns <see langword="true"/>, as the core
    /// does for a call that was a fault, since no completion follows it.
    /// </remarks>
    [Export("runMember:call:bytes:length:")]
    public bool RunAwaited(int member, long call, IntPtr bytes, nint length)
    {
        try
        {
            var exporter = Exporter;
            return !TryArgument(exporter, member, bytes, length, out var argument) ||
                exporter.RunAwaited(member, call, argument);
        }
        catch (Exception failure)
        {
            Fail(failure);
            return true;
        }
    }

    /// <remarks>
    /// Asks the exporter to cancel a call run with <see cref="RunAwaited"/>, with <see cref="OahuExporter.Cancel"/>:
    /// the token of the call's own, which a method that takes one was given, is cancelled within this call, and the
    /// sink's <c>completeCall:</c> still follows once the method's <see cref="Task"/> ends. An id that names no call
    /// that can be cancelled is ignored.
    /// </remarks>
    [Export("cancelCall:")]
    public void Cancel(long call)
    {
        try
        {
            Exporter.Cancel(call);
        }
        catch (Exception failure)
        {
            Fail(failure);
        }
    }

    // Checks a member's argument as the port's contract states it, and reports a broken rule as a fault.
    private static unsafe bool TryArgument(
        OahuExporter exporter, int member, IntPtr bytes, nint length, out ReadOnlySpan<byte> argument)
    {
        argument = default;
        var name = member.ToString(CultureInfo.InvariantCulture);
        if (length < 0)
        {
            exporter.ReportFault(
                $"Member {name} was run with a negative argument length, {length.ToString(CultureInfo.InvariantCulture)}.");
            return false;
        }

        if (length > int.MaxValue)
        {
            exporter.ReportFault(
                $"Member {name} was run with an argument of {length.ToString(CultureInfo.InvariantCulture)} bytes, more than a member argument can hold.");
            return false;
        }

        if (bytes == IntPtr.Zero && length != 0)
        {
            exporter.ReportFault(
                $"Member {name} was run with a null argument and a length of {length.ToString(CultureInfo.InvariantCulture)}.");
            return false;
        }

        argument = new ReadOnlySpan<byte>((void*)bytes, (int)length);
        return true;
    }

    [Export("reportFault:")]
    public void ReportFault(string message)
    {
        try
        {
            if (_exporter is null || _disposed)
                EndAfterDispose(message);
            _exporter.ReportFault(message);
        }
        catch (Exception failure)
        {
            OahuLoop.EndProcess(failure);
        }
    }

    // Only a disposing call releases the sink: Swift's connection runs on the main thread, and a finalizer does not.
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing)
            {
                _disposed = true;
                try
                {
                    _exporter?.Dispose();
                }
                finally
                {
                    _sink?.Dispose();
                }
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    // The host's fault sink sees the failure first. In an app it ends the process there; a sink that returns does not
    // keep the screen running. The end names the port and the failure's type: EndProcess would read the message only
    // of an Oahu exception, and the failure's own message may run app code or carry app values.
    private void Fail(Exception failure)
    {
        var message = "The " + ApplePlatform.Name + " port failed with " + OahuExceptionDescription.TypeName(failure) + ".";
        try
        {
            _exporter?.ReportFault(message, failure);
        }
        finally
        {
            Environment.FailFast(message);
        }
    }

    // Swift's own diagnostic is Oahu text with no application values, so it is kept.
    [DoesNotReturn]
    private static OahuExporter EndAfterDispose(string? nativeFault)
    {
        Environment.FailFast(nativeFault is null ? DisposedMessage : DisposedMessage + " It reported: " + nativeFault);
        throw new UnreachableException();
    }
}
