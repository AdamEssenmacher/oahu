import Foundation

/// A time of day: a reading of a clock from midnight to the last tick of 100 nanoseconds before the next midnight,
/// with no day and no time zone. It holds only a time in that range, so a writer never refuses one.
@frozen
public struct OahuTime: Hashable, Comparable, Sendable {
    @usableFromInline
    let ticks: Int64

    /// The ticks of midnight and of the last tick before the next midnight.
    @inlinable
    static var range: ClosedRange<Int64> { 0...863_999_999_999 }

    private static let ticksPerSecond: Int64 = 10_000_000

    @inlinable
    init(unchecked ticks: Int64) {
        self.ticks = ticks
    }

    /// Creates the time at the start of that second, or nil unless the hour is in `0..<24` and the minute and the
    /// second are in `0..<60`.
    public init?(hour: Int, minute: Int, second: Int = 0) {
        guard (0..<24).contains(hour), (0..<60).contains(minute), (0..<60).contains(second) else { return nil }
        self.init(unchecked: Int64((hour * 60 + minute) * 60 + second) * Self.ticksPerSecond)
    }

    /// Creates the time this many ticks of 100 nanoseconds after midnight, or nil outside 0...863,999,999,999.
    public init?(ticksSinceMidnight: Int64) {
        guard Self.range.contains(ticksSinceMidnight) else { return nil }
        self.init(unchecked: ticksSinceMidnight)
    }

    /// The hour, from 0 to 23.
    public var hour: Int { Int(ticks / (3_600 * Self.ticksPerSecond)) }

    /// The minute of the hour, from 0 to 59.
    public var minute: Int { Int(ticks / (60 * Self.ticksPerSecond) % 60) }

    /// The second of the minute, from 0 to 59.
    public var second: Int { Int(ticks / Self.ticksPerSecond % 60) }

    /// The ticks of 100 nanoseconds since midnight, from 0 to 863,999,999,999.
    public var ticksSinceMidnight: Int64 { ticks }

    /// The reading the zone's clocks show at that instant, or nil when the date is not finite. The zone's offset from
    /// GMT at that instant is added to it, and a part of a tick is rounded down, towards midnight.
    public init?(_ date: Date, in zone: TimeZone) {
        let seconds = date.timeIntervalSinceReferenceDate
        guard seconds.isFinite else { return nil }
        let offset = zone.secondsFromGMT(for: date)
        // Beyond 2^46 seconds a Date holds at most 64 parts of a second, so the rest of a day is exact in a Double and
        // its ticks are whole.
        guard abs(seconds) < 0x1p46 else {
            let rest = (seconds.truncatingRemainder(dividingBy: 86_400) + Double(offset) + 172_800)
                .truncatingRemainder(dividingBy: 86_400)
            self.init(unchecked: Int64(rest * Double(Self.ticksPerSecond)))
            return
        }
        // The local midnight at or before the date, in seconds since 2001, an integer.
        let days = OahuDay.daysSince1970(seconds, offset: offset) - OahuDay.referenceDays
        let midnight = Double(days) * 86_400 - Double(offset)
        func reading(_ ticks: Int64) -> Double { midnight + Double(ticks) / Double(Self.ticksPerSecond) }
        let nearest = Int64(((seconds - midnight) * Double(Self.ticksPerSecond)).rounded())
        // Scaling can round onto a tick from either side. Compare in Date's own representation, as an instant does,
        // so a decoded time and the instant before it stay distinct. The date is before the next midnight, so this
        // stays below 864,000,000,000 ticks.
        self.init(unchecked: seconds < reading(nearest) ? nearest - 1 : nearest)
    }

    /// That reading on 2001-01-01 GMT, the day a `Date` counts from.
    public var gmtDate: Date {
        Date(timeIntervalSinceReferenceDate: Double(ticks) / Double(Self.ticksPerSecond))
    }

    /// Orders times from midnight to the last tick of the day.
    @inlinable
    public static func < (lhs: OahuTime, rhs: OahuTime) -> Bool {
        lhs.ticks < rhs.ticks
    }
}
