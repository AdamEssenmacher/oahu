import Foundation

/// One screen's managed exporter, after the host has checked the contract hash.
///
/// C# implements it and native code calls it. The connection calls ``connect(_:)``, ``subscribe(_:)``,
/// ``unsubscribe(_:)`` and ``run(_:bytes:length:)`` on the UI thread, and a call may deliver messages to the sink
/// before it returns. The host owns the port until the screen closes.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUPort`, selectors `connectSink:`,
/// `subscribeStream:`, `unsubscribeStream:`, `runMember:bytes:length:` and `reportFault:`.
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
/// screen. It may call the port back during ``receive(_:bytes:length:)``, to subscribe, unsubscribe or run a member.
///
/// The Objective-C names are fixed, because the .NET host binds them: protocol `OAHUSink`, selector
/// `receiveStream:bytes:length:`.
@objc(OAHUSink)
public protocol OahuSink: NSObjectProtocol {
    /// Receives one message of one stream: the bytes of one value, or of one keyed-list batch.
    ///
    /// The bytes are read-only and valid only during this call. To use them later, copy them before returning.
    /// `length` is never negative, and `bytes` may be null only when `length` is zero; null `bytes` with a nonzero
    /// `length` is a fault.
    @objc(receiveStream:bytes:length:)
    func receive(_ stream: Int32, bytes: UnsafeRawPointer?, length: Int)
}
