enum WireDuration {
    private static let ticksPerSecond: Int64 = 10_000_000
    private static let attosecondsPerTick: Int64 = 100_000_000_000

    // The shortest duration that rounds down to Int64.min ticks, and the shortest that rounds down past Int64.max.
    // Anything from the first up to, not including, the second has whole seconds well inside Int64, so its
    // `components` cannot trap, as they do for a duration of more seconds than an Int64 holds.
    private static let lowest = duration(Int64.min)
    private static let beyond = duration(Int64.max) + duration(1)

    // Every Int64 count of ticks is a Duration exactly: a Duration holds about 1.7e20 seconds either way, and the
    // ticks are about 9.2e11 seconds.
    static func duration(_ ticks: Int64) -> Duration {
        let (seconds, rest) = ticks.quotientAndRemainder(dividingBy: ticksPerSecond)
        return Duration(secondsComponent: seconds, attosecondsComponent: rest * attosecondsPerTick)
    }

    static func ticks(_ value: Duration) throws(OahuWriteError) -> Int64 {
        guard value >= lowest, value < beyond else { throw OahuWriteError.durationOutOfRange }
        // Both components carry the duration's sign. A negative part of a tick rounds down to the tick before it,
        // so every duration goes to the tick at or before it, as an instant goes to the millisecond at or before it.
        let (seconds, attoseconds) = value.components
        let (part, remainder) = attoseconds.quotientAndRemainder(dividingBy: attosecondsPerTick)
        // In range: the guard bounds the sum, and each term is within it.
        return seconds * ticksPerSecond + (remainder < 0 ? part - 1 : part)
    }
}
