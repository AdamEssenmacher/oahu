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

    /// The reading the zone's clocks show at that instant, or nil when the date is not finite: the exact local reading,
    /// with a part of a tick rounded down, towards the start of the day. The zone's offset from GMT is the one it has at
    /// the start of the whole second the date falls in, as for an `OahuDay`.
    ///
    /// A `Date` near the present holds steps of about 119 nanoseconds, coarser than a tick, so about one in six of the
    /// ticks in such a date's second is not any `Date`'s reading.
    public init?(_ date: Date, in zone: TimeZone) {
        let seconds = date.timeIntervalSinceReferenceDate
        guard seconds.isFinite else { return nil }
        let offset = zone.secondsFromGMT(for: Date(timeIntervalSinceReferenceDate: seconds.rounded(.down)))
        // Split towards zero, so the fraction is exact and has the date's sign. A floor would round a tiny negative
        // fraction up to a whole second.
        let whole = seconds.rounded(.towardZero)
        let fraction = seconds - whole
        // Exact for any size, and an integer of seconds within a day either way.
        let second = Int64(whole.truncatingRemainder(dividingBy: 86_400)) + Int64(offset)
        let localSecond = (second % 86_400 + 86_400) % 86_400
        let ticks = localSecond * Self.ticksPerSecond + Self.floorTicks(fraction)
        let ticksPerDay = Self.range.upperBound + 1
        self.init(unchecked: (ticks % ticksPerDay + ticksPerDay) % ticksPerDay)
    }

    /// The exact product's floor of a fraction of a second, in ticks, between -10^7 and 10^7.
    static func floorTicks(_ fraction: Double) -> Int64 {
        let scale = Double(ticksPerSecond)
        let floor = (fraction * scale).rounded(.down)
        // Off only when the product rounded up onto an integer: the fused difference is exact in sign.
        return Int64(floor.addingProduct(-fraction, scale) > 0 ? floor - 1 : floor)
    }

    /// The reading on 2001-01-01 GMT, the day a `Date` counts from: the earliest `Date` not before the tick. A whole
    /// second is exact; most other ticks are not a `Date`, and the next `Date` after the tick is used. So
    /// `OahuTime(time.gmtDate, in: .gmt) == time` for every time of day.
    public var gmtDate: Date {
        let scale = Double(Self.ticksPerSecond)
        let seconds = Double(ticks) / scale
        // Below the exact tick when the fused difference is negative; the quotient is the nearest, so the next is above.
        let below = (-Double(ticks)).addingProduct(seconds, scale) < 0
        return Date(timeIntervalSinceReferenceDate: below ? seconds.nextUp : seconds)
    }

    /// Orders times from midnight to the last tick of the day.
    @inlinable
    public static func < (lhs: OahuTime, rhs: OahuTime) -> Bool {
        lhs.ticks < rhs.ticks
    }
}
