import Foundation

/// One screen's managed exporter, after the host has checked the contract hash.
///
/// C# implements it and native code calls it. The connection calls ``connect(_:)``, ``subscribe(_:)``,
/// ``unsubscribe(_:)``, ``run(_:bytes:length:)``, ``run(_:call:bytes:length:)`` and ``cancel(_:)`` on the UI thread,
/// and a call may deliver messages to the sink before it returns. The host owns the port until the screen closes.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUPort`, selectors `connectSink:`,
/// `subscribeStream:`, `unsubscribeStream:`, `runMember:bytes:length:`, `runMember:call:bytes:length:`,
/// `cancelCall:` and `reportFault:`.
@objc(OAHUPort)
public protocol OahuPort: NSObjectProtocol {
    /// Attaches the screen's single sink, before any stream is subscribed.
    @objc(connectSink:)
    func connect(_ sink: OahuSink)

    /// Subscribes the screen to a stream. Current values and rows are delivered through the sink within this call.
    @objc(subscribeStream:)
    func subscribe(_ stream: Int32)

    /// Detaches the stream. Unsubscribing a stream that is not subscribed does nothing.
    @objc(unsubscribeStream:)
    func unsubscribe(_ stream: Int32)

    /// Runs a member with its argument in the wire format. A member may cause nested delivery.
    ///
    /// The port reads all `length` bytes before it returns, and the caller may release them then. A member that takes
    /// no value has no bytes. `length` is never negative, and `bytes` may be null only when `length` is zero; null
    /// `bytes` with a nonzero `length` is a fault.
    @objc(runMember:bytes:length:)
    func run(_ member: Int32, bytes: UnsafeRawPointer?, length: Int)

    /// Runs a member as ``run(_:bytes:length:)`` does, and says whether the sink is to be told later that its work has
    /// completed.
    ///
    /// `call` is the native side's id for the call, which the port only hands back, to ``OahuSink/complete(_:)``. The
    /// port returns true when the member's work was over when the call returned: a method that returns nothing, an
    /// edit, a method that threw, a `Task` that had already ended, and a call that was a fault. No completion follows
    /// then. It returns false when the method's `Task` is still running: the sink's ``OahuSink/complete(_:)`` is then
    /// called once with `call`, in a later pass of the UI thread's run loop, after what the method changed has been
    /// delivered, unless the screen's close begins or the managed loop ends first. The one exception is a C# event
    /// source that holds occurrences for its first observer: what it holds, and what it publishes while it waits to
    /// release them, arrive after its release, which can come after the completion. The bytes follow the rules of
    /// ``run(_:bytes:length:)``.
    @objc(runMember:call:bytes:length:)
    func run(_ member: Int32, call: Int64, bytes: UnsafeRawPointer?, length: Int) -> Bool

    /// Asks the exporter to cancel a call it ran with ``run(_:call:bytes:length:)``, and for which it returned false,
    /// whose completion has not come.
    ///
    /// Cancelling asks, and ends nothing: a C# method that takes a cancellation token sees the token of its call
    /// cancelled, within this call, and decides when its `Task` ends. The sink's ``OahuSink/complete(_:)`` still
    /// follows then, once, as for any such call. A method that takes no token is not affected. The port ignores an id
    /// that is not waiting, since a cancel can cross the completion on its way: one it never ran, one it answered true
    /// for, one whose call has completed, and one cancelled already. The connection calls it at most once for a call,
    /// only while the call waits, and never after the screen closes or a fault.
    @objc(cancelCall:)
    func cancel(_ call: Int64)

    /// Reports a fault the connection detected, synchronously, on the thread where it detected it.
    ///
    /// The connection calls it for each fault it detects. The port reports the fault to the host once, and the host
    /// normally ends the process inside this call. A test or preview port can record the fault and return; Swift then
    /// stops where the fault was detected, without unwinding. No implementation may raise an exception across this
    /// boundary. For a rejected keyed-list batch the call comes while the sink is still receiving that batch.
    @objc(reportFault:)
    func reportFault(_ message: String)
}

/// The screen's sink: receives each message, with the number of the stream it belongs to.
///
/// The native connection implements it and C# calls it, on the UI thread only. One sink receives every stream of the
/// screen, and the completion of each call the port ran awaited. It may call the port back during
/// ``receive(_:bytes:length:)`` and ``complete(_:)``, to subscribe, unsubscribe or run a member.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUSink`, selectors
/// `receiveStream:bytes:length:` and `completeCall:`.
@objc(OAHUSink)
public protocol OahuSink: NSObjectProtocol {
    /// Receives one message of one stream: the bytes of one value, or of one keyed-list batch.
    ///
    /// The bytes are read-only and valid only during this call. To use them later, copy them before returning.
    /// `length` is never negative, and `bytes` may be null only when `length` is zero; null `bytes` with a nonzero
    /// `length` is a fault.
    @objc(receiveStream:bytes:length:)
    func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int)

    /// Is told that a call the port ran with ``OahuPort/run(_:call:bytes:length:)``, and for which it returned false,
    /// has completed. It comes once for such a call, outside any other call to the port or the sink, after the
    /// messages that carry what the method changed. The one exception is a C# event source that holds occurrences for
    /// its first observer: what it holds, and what it publishes while it waits to release them, arrive after its
    /// release, which can come after the completion. It carries no value and no outcome.
    @objc(completeCall:)
    func complete(_ call: Int64)
}
