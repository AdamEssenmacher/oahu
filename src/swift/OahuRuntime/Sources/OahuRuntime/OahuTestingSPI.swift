// The `OahuTesting` SPI: what Oahu's own checks of a host need from the shipped runtime, and nothing an app uses.
//
// The iOS host's smoke app builds its Swift fixture against the XCFrameworks the AdamE.Oahu.iOS package ships, whose
// private module interfaces carry this SPI, and imports the runtime with `@_spi(OahuTesting) import OahuRuntime`. A
// client that imports the runtime without naming the group does not see it. It is not public API: no app should import
// it, and any release can change or remove it.
//
// The group has two symbols, both below: `OahuConnection.init(port:onStop:)`, whose stop a check can log instead of
// ending the process, and `OahuConnection.open(_:requiresReplay:decode:apply:finish:)`. Each wraps what the runtime's
// own tests use, and adds no behaviour of its own.

extension OahuConnection {
    /// Connects to the port, as `init(port:)` does, and runs `onStop` after a fault has been reported in place of
    /// ending the process. A check passes one that returns, and the connection stays faulted.
    ///
    /// Part of the `OahuTesting` SPI: not public API.
    @_spi(OahuTesting)
    public convenience init(port: OahuPort, onStop: @escaping @Sendable (String) -> Void) {
        self.init(port: port, stop: onStop)
    }

    /// Opens a stream with the connection's own rules, as a typed opener does, and lets the caller see each step
    /// apart: `decode` runs inside the delivery that carried a message, `apply` after every message that arrived
    /// before it, and `finish` once, when the stream ends.
    ///
    /// Part of the `OahuTesting` SPI: not public API.
    @_spi(OahuTesting)
    public func open<Value>(
        _ stream: Int32,
        requiresReplay: Bool,
        decode: @escaping @MainActor (inout OahuReader) throws(OahuFormatError) -> Value,
        apply: @escaping @MainActor (Value) -> Void,
        finish: @escaping @MainActor () -> Void
    ) {
        let handler = StreamHandler(
            decode: { (reader: inout OahuReader) throws(StreamDecodeFailure) -> StreamApply in
                let value = try StreamDecodeFailure.reading { () throws(OahuFormatError) in try decode(&reader) }
                return { apply(value) }
            },
            finish: finish)
        open(stream: stream, requiresReplay: requiresReplay, handler: handler)
    }
}
