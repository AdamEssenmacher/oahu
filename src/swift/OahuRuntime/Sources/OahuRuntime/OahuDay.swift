import Foundation

/// A calendar day from 0001-01-01 to 9999-12-31 in the proleptic Gregorian calendar, with no time of day and no time
/// zone. It holds only a day in that range, so a writer never refuses one.
///
/// The Gregorian rule for leap years applies to every year, also before 1582, so 1582-10-10 is a day and 1500 is not
/// a leap year. Foundation's Gregorian `Calendar` follows the Julian calendar before 1582-10-15, so this type counts
/// its days itself.
@frozen
public struct OahuDay: Hashable, Comparable, Sendable {
    /// The days since 1970-01-01, within `OahuDay.range`.
    @usableFromInline
    let daysSince1970: Int32

    /// The day counts of 0001-01-01 and 9999-12-31.
    @inlinable
    static var range: ClosedRange<Int32> { -719_162...2_932_896 }

    @inlinable
    init(unchecked daysSince1970: Int32) {
        self.daysSince1970 = daysSince1970
    }

    /// The day `daysSince1970` days after 1970-01-01, or nil outside 0001-01-01 through 9999-12-31.
    init?(daysSince1970: Int) {
        guard let days = Int32(exactly: daysSince1970), Self.range.contains(days) else { return nil }
        self.init(unchecked: days)
    }

    /// Creates the day with these components, or nil unless they name a real day from 0001-01-01 to 9999-12-31 in
    /// the proleptic Gregorian calendar.
    public init?(year: Int, month: Int, day: Int) {
        guard (1...9999).contains(year), (1...12).contains(month),
            (1...Self.daysInMonth(year: year, month: month)).contains(day)
        else { return nil }
        self.init(unchecked: Int32(Self.daysFromCivil(year: year, month: month, day: day)))
    }

    /// The year, from 1 to 9999.
    public var year: Int { components.year }

    /// The month, from 1 for January to 12 for December.
    public var month: Int { components.month }

    /// The day of the month, from 1.
    public var day: Int { components.day }

    /// The day the zone's clocks show at that instant, or nil when the date is not finite or that day is outside
    /// 0001-01-01 through 9999-12-31. The zone's offset from GMT is the one it has at the start of the whole second the
    /// date falls in, and the day is the one that second's local reading falls in.
    public init?(_ date: Date, in zone: TimeZone) {
        let seconds = date.timeIntervalSinceReferenceDate
        // Far wider than the valid days, so the whole second and the day count fit.
        guard seconds.isFinite, abs(seconds) < 1e12 else { return nil }
        let second = seconds.rounded(.down)
        let offset = zone.secondsFromGMT(for: Date(timeIntervalSinceReferenceDate: second))
        self.init(daysSince1970: Self.floorDivide(Int(second) + offset, 86_400) + Self.referenceDays)
    }

    /// Midnight GMT at the start of the day, exactly.
    ///
    /// Foundation's Gregorian calendar follows the Julian calendar before 1582-10-15, so a date picker or a date
    /// formatter in GMT labels an earlier day wrongly: 1582-10-10 shows as 1582-09-30, and 0001-01-01 as 0001-01-03.
    /// Show such a day from `year`, `month` and `day` instead.
    public var gmtDate: Date {
        Date(timeIntervalSince1970: Double(daysSince1970) * 86_400)
    }

    /// Orders days from the earlier to the later.
    @inlinable
    public static func < (lhs: OahuDay, rhs: OahuDay) -> Bool {
        lhs.daysSince1970 < rhs.daysSince1970
    }

    // The days of 1970 to 2001, which Date counts from.
    static let referenceDays = 11_323

    /// The quotient rounded down, towards negative infinity, for a positive divisor.
    static func floorDivide(_ dividend: Int, _ divisor: Int) -> Int {
        let (quotient, remainder) = dividend.quotientAndRemainder(dividingBy: divisor)
        return remainder < 0 ? quotient - 1 : quotient
    }

    static func isLeap(_ year: Int) -> Bool {
        year % 4 == 0 && (year % 100 != 0 || year % 400 == 0)
    }

    static func daysInMonth(year: Int, month: Int) -> Int {
        switch month {
        case 2: isLeap(year) ? 29 : 28
        case 4, 6, 9, 11: 30
        default: 31
        }
    }

    // Howard Hinnant's days_from_civil and civil_from_days: a year that starts on March 1, so a leap day is its last
    // day, in eras of 400 years. Every year here is positive, so the divisions need no adjustment for negatives.
    static func daysFromCivil(year: Int, month: Int, day: Int) -> Int {
        let year = month <= 2 ? year - 1 : year
        let era = year / 400
        let yearOfEra = year - era * 400
        let dayOfYear = (153 * (month > 2 ? month - 3 : month + 9) + 2) / 5 + day - 1
        let dayOfEra = yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear
        return era * 146_097 + dayOfEra - 719_468
    }

    var components: (year: Int, month: Int, day: Int) {
        // From 0000-03-01, so every count here is positive.
        let shifted = Int(daysSince1970) + 719_468
        let era = shifted / 146_097
        let dayOfEra = shifted - era * 146_097
        let yearOfEra = (dayOfEra - dayOfEra / 1_460 + dayOfEra / 36_524 - dayOfEra / 146_096) / 365
        let dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100)
        let shiftedMonth = (5 * dayOfYear + 2) / 153
        let day = dayOfYear - (153 * shiftedMonth + 2) / 5 + 1
        let month = shiftedMonth < 10 ? shiftedMonth + 3 : shiftedMonth - 9
        return (yearOfEra + era * 400 + (month <= 2 ? 1 : 0), month, day)
    }
}
