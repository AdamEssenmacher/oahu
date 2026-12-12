import OahuRuntime
import Testing

struct DurationTests {
    // TimeSpan.MaxValue and TimeSpan.MinValue, the ends of the wire's range, as seconds and nanoseconds.
    private static let longest = Duration.seconds(922_337_203_685) + .nanoseconds(477_580_700)
    private static let mostNegative = Duration.seconds(-922_337_203_685) - .nanoseconds(477_580_800)

    private func ticks(_ ticks: Int64) throws -> [UInt8] {
        try OahuWriter.encode { writer throws(OahuWriteError) in writer.writeDurationTicks(ticks) }
    }

    private func writtenTicks(_ value: Duration) throws -> Int64 {
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeDuration(value) }
        var reader = OahuReader(message)
        let ticks = try reader.readDurationTicks()
        try reader.ensureEnd()
        return ticks
    }

    @Test(arguments: [
        (Int64.min, mostNegative),
        (Int64.min + 1, mostNegative + .nanoseconds(100)),
        (-10_000_001, .seconds(-1) - .nanoseconds(100)),
        (-10_000_000, .seconds(-1)),
        (-9_999_999, .nanoseconds(-999_999_900)),
        (-1, .nanoseconds(-100)),
        (0, .zero),
        (1, .nanoseconds(100)),
        (9_999_999, .nanoseconds(999_999_900)),
        (10_000_000, .seconds(1)),
        (864_000_000_000, .seconds(86_400)),
        (Int64.max - 1, longest - .nanoseconds(100)),
        (Int64.max, longest),
    ] as [(Int64, Duration)])
    func everyTickCountReadsExactlyAndWritesBack(_ count: Int64, _ expected: Duration) throws {
        let message = try ticks(count)
        var reader = OahuReader(message)
        let duration = try reader.readDuration()
        try reader.ensureEnd()
        #expect(duration == expected)
        let written = try OahuWriter.encode { writer throws(OahuWriteError) in try writer.writeDuration(duration) }
        #expect(written == message)
    }

    @Test func aMalformedLongIsRefused() {
        let rejected = rejection([0x80]) { reader throws(OahuFormatError) in _ = try reader.readDuration() }
        #expect(rejected?.error.reason == .truncatedVarUInt)
        #expect(rejected?.error.offset == 0)
    }

    // Towards negative infinity, as Kotlin's codec does and as an instant's part of a millisecond is: every duration
    // goes to the tick at or before it.
    @Test(arguments: [
        (Duration.nanoseconds(99), Int64(0)),
        (.nanoseconds(100), 1),
        (.nanoseconds(199), 1),
        (.nanoseconds(-1), -1),
        (.nanoseconds(-100), -1),
        (.nanoseconds(-101), -2),
        (Duration(secondsComponent: 0, attosecondsComponent: 1), 0),
        (Duration(secondsComponent: 0, attosecondsComponent: -1), -1),
        (Duration(secondsComponent: -1, attosecondsComponent: -1), -10_000_001),
        (Duration(secondsComponent: -1, attosecondsComponent: 500_000_000_000_000_000), -5_000_000),
        (.seconds(-3) + .nanoseconds(50), -30_000_000),
    ] as [(Duration, Int64)])
    func aPartOfATickIsRoundedDown(_ value: Duration, _ expected: Int64) throws {
        #expect(try writtenTicks(value) == expected)
    }

    @Test func theEndsOfTheRangeAreWritten() throws {
        #expect(try writtenTicks(Self.mostNegative) == .min)
        #expect(try writtenTicks(Self.longest) == .max)
        // The last attosecond before the tick past the end is still a part of the last tick.
        #expect(
            try writtenTicks(Duration(secondsComponent: 922_337_203_685, attosecondsComponent: 477_580_799_999_999_999))
                == .max)
    }

    @Test(arguments: [
        // One attosecond before the first tick, which rounds down past Int64.min.
        Duration(secondsComponent: -922_337_203_685, attosecondsComponent: -477_580_800_000_000_001),
        // The tick after Int64.max.
        longest + .nanoseconds(100),
        .seconds(Int64.max),
        .seconds(Int64.min),
        // More seconds than an Int64 holds, where a Duration's components would stop the process.
        .seconds(Int64.max) * 10,
        .seconds(Int64.min) * 10,
    ])
    func aDurationPastTheRangeIsRefusedAndStopsTheMessage(_ value: Duration) throws {
        let encoded = Result { () throws(OahuWriteError) in
            try OahuWriter.encode { writer throws(OahuWriteError) in
                writer.writeBool(true)
                #expect(throws: OahuWriteError.durationOutOfRange) { try writer.writeDuration(value) }
                try writer.writeDuration(.zero)
            }
        }
        #expect(throws: OahuWriteError.durationOutOfRange) { try encoded.get() }
    }
}
