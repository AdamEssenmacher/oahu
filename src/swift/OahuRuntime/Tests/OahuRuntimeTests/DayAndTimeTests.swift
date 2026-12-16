import Foundation
@testable import OahuRuntime
import Testing

private let earliestDays = -719_162
private let latestDays = 2_932_896
private let latestTicks: Int64 = 863_999_999_999

private func day(_ year: Int, _ month: Int, _ day: Int) throws -> OahuDay {
    try #require(OahuDay(year: year, month: month, day: day))
}

private func time(_ hour: Int, _ minute: Int, _ second: Int = 0) throws -> OahuTime {
    try #require(OahuTime(hour: hour, minute: minute, second: second))
}

private func zone(_ identifier: String) throws -> TimeZone {
    try #require(TimeZone(identifier: identifier))
}

private func instant(_ text: String) throws -> Date {
    try #require(ISO8601DateFormatter().date(from: text))
}

struct DayTests {
    @Test func onlyRealDaysOfYearsOneToTenThousandAreDays() throws {
        #expect(OahuDay(year: 2023, month: 2, day: 30) == nil)
        #expect(OahuDay(year: 2023, month: 2, day: 29) == nil)
        #expect(OahuDay(year: 2023, month: 4, day: 31) == nil)
        #expect(OahuDay(year: 2023, month: 1, day: 0) == nil)
        #expect(OahuDay(year: 2023, month: 1, day: 32) == nil)
        #expect(OahuDay(year: 2023, month: 0, day: 1) == nil)
        #expect(OahuDay(year: 2023, month: 13, day: 1) == nil)
        #expect(OahuDay(year: 0, month: 12, day: 31) == nil)
        #expect(OahuDay(year: 10_000, month: 1, day: 1) == nil)
        #expect(OahuDay(year: -1, month: 1, day: 1) == nil)
        #expect(OahuDay(year: .max, month: .max, day: .max) == nil)
        #expect(OahuDay(year: 1500, month: 2, day: 29) == nil)
        #expect(OahuDay(year: 1900, month: 2, day: 29) == nil)
        #expect(OahuDay(year: 1600, month: 2, day: 29) != nil)
        #expect(OahuDay(year: 2000, month: 2, day: 29) != nil)
        #expect(OahuDay(year: 2024, month: 2, day: 29) != nil)
        #expect(OahuDay(year: 2023, month: 12, day: 31) != nil)
    }

    @Test func daysAreProlepticGregorian() throws {
        // Foundation's Gregorian calendar has no such days: it is Julian before 1582-10-15.
        let tenth = try day(1582, 10, 10)
        #expect((tenth.year, tenth.month, tenth.day) == (1582, 10, 10))
        #expect(try day(1582, 10, 15).daysSince1970 - day(1582, 10, 4).daysSince1970 == 11)
        #expect(try day(1, 1, 1).daysSince1970 == Int32(earliestDays))
        #expect(try day(9999, 12, 31).daysSince1970 == Int32(latestDays))
        #expect(try day(1970, 1, 1).daysSince1970 == 0)
        #expect(try day(1969, 12, 31).daysSince1970 == -1)
        #expect(try day(2024, 2, 29).daysSince1970 == 19_782)
        #expect(try day(2001, 1, 1).daysSince1970 == 11_323)
    }

    @Test func theCountHoldsOnlyTheValidDays() throws {
        #expect(OahuDay(daysSince1970: earliestDays - 1) == nil)
        #expect(OahuDay(daysSince1970: latestDays + 1) == nil)
        #expect(OahuDay(daysSince1970: .min) == nil)
        #expect(OahuDay(daysSince1970: .max) == nil)
        let earliest = try #require(OahuDay(daysSince1970: earliestDays))
        let latest = try #require(OahuDay(daysSince1970: latestDays))
        #expect((earliest.year, earliest.month, earliest.day) == (1, 1, 1))
        #expect((latest.year, latest.month, latest.day) == (9999, 12, 31))
    }

    @Test func everyDayRoundTripsThroughItsComponentsAndFollowsTheDayBefore() throws {
        var failures: [String] = []
        var previous = OahuDay(unchecked: Int32(earliestDays)).components
        #expect(previous == (1, 1, 1))
        for count in Int32(earliestDays)...Int32(latestDays) where failures.count < 10 {
            let value = OahuDay(unchecked: count)
            let parts = value.components
            if OahuDay(year: parts.year, month: parts.month, day: parts.day) != value {
                failures.append("\(count) reads as \(parts), which makes another day")
            }
            if count > earliestDays {
                let monthLength = OahuDay.daysInMonth(year: previous.year, month: previous.month)
                let expected =
                    previous.day < monthLength
                    ? (previous.year, previous.month, previous.day + 1)
                    : previous.month < 12 ? (previous.year, previous.month + 1, 1) : (previous.year + 1, 1, 1)
                if parts != expected { failures.append("\(count) is \(parts) after \(previous)") }
            }
            previous = parts
        }
        #expect(failures.isEmpty, "\(failures)")
        #expect(previous == (9999, 12, 31))
    }

    @Test func daysOrderByTheirCount() throws {
        #expect(try day(1, 1, 1) < day(1, 1, 2))
        #expect(try day(1999, 12, 31) < day(2000, 1, 1))
        #expect(try day(2024, 2, 28) < day(2024, 2, 29))
        #expect(try !(day(2024, 3, 1) < day(2024, 2, 29)))
        #expect(try !(day(2024, 3, 1) < day(2024, 3, 1)))
        #expect(try day(2024, 3, 1) == day(2024, 3, 1))
        #expect(try Set([day(2024, 3, 1), day(2024, 3, 1), day(2024, 3, 2)]).count == 2)
    }

    @Test func aDayRoundTripsThroughItsGMTMidnight() throws {
        var random = SeededGenerator(state: 1)
        let counts = [earliestDays, earliestDays + 1, -1, 0, 1, 11_323, latestDays - 1, latestDays]
            + (0..<4_000).map { _ in Int.random(in: earliestDays...latestDays, using: &random) }
        for count in counts {
            let value = try #require(OahuDay(daysSince1970: count))
            #expect(value.gmtDate == Date(timeIntervalSince1970: Double(count) * 86_400))
            #expect(OahuDay(value.gmtDate, in: .gmt) == value, "day \(count)")
            let before = Date(timeIntervalSinceReferenceDate: value.gmtDate.timeIntervalSinceReferenceDate.nextDown)
            #expect(OahuDay(before, in: .gmt) == OahuDay(daysSince1970: count - 1), "before day \(count)")
        }
    }

    @Test func aDateIsTheDayTheZonesClocksShow() throws {
        // Beirut skipped from 00:00 to 01:00 on 2023-03-26, so that day had no midnight.
        let beirut = try zone("Asia/Beirut")
        #expect(OahuDay(try instant("2023-03-25T21:59:59Z"), in: beirut) == (try day(2023, 3, 25)))
        #expect(OahuDay(try instant("2023-03-25T22:00:00Z"), in: beirut) == (try day(2023, 3, 26)))
        #expect(OahuDay(try instant("2023-03-25T22:30:00Z"), in: beirut) == (try day(2023, 3, 26)))
        // Santiago skipped from 00:00 to 01:00 on 2022-09-11.
        let santiago = try zone("America/Santiago")
        #expect(OahuDay(try instant("2022-09-11T03:59:59Z"), in: santiago) == (try day(2022, 9, 10)))
        #expect(OahuDay(try instant("2022-09-11T04:00:00Z"), in: santiago) == (try day(2022, 9, 11)))
        let newYork = try zone("America/New_York")
        #expect(OahuDay(try instant("2026-03-08T04:59:59Z"), in: newYork) == (try day(2026, 3, 7)))
        #expect(OahuDay(try instant("2026-03-08T05:00:00Z"), in: newYork) == (try day(2026, 3, 8)))
        #expect(OahuDay(try instant("2026-03-08T07:00:00Z"), in: newYork) == (try day(2026, 3, 8)))
        // Apia skipped 2011-12-30, from the end of the 29th to the start of the 31st.
        let apia = try zone("Pacific/Apia")
        #expect(OahuDay(try instant("2011-12-30T09:59:59Z"), in: apia) == (try day(2011, 12, 29)))
        #expect(OahuDay(try instant("2011-12-30T10:00:00Z"), in: apia) == (try day(2011, 12, 31)))
        // East of GMT the local day starts before GMT's; west of it, after.
        let kiritimati = try zone("Pacific/Kiritimati")
        #expect(OahuDay(try instant("2024-02-28T10:00:00Z"), in: kiritimati) == (try day(2024, 2, 29)))
        #expect(OahuDay(try instant("2024-02-28T09:59:59Z"), in: kiritimati) == (try day(2024, 2, 28)))
        let pagoPago = try zone("Pacific/Pago_Pago")
        #expect(OahuDay(try instant("2024-03-01T10:59:59Z"), in: pagoPago) == (try day(2024, 2, 29)))
        #expect(OahuDay(try instant("2024-03-01T11:00:00Z"), in: pagoPago) == (try day(2024, 3, 1)))
    }

    @Test func dateOutsideTheDaysIsNoDay() throws {
        let first = Date(timeIntervalSince1970: Double(earliestDays) * 86_400)
        let end = Date(timeIntervalSince1970: Double(latestDays + 1) * 86_400)
        #expect(OahuDay(first, in: .gmt) == OahuDay(daysSince1970: earliestDays))
        #expect(OahuDay(Date(timeIntervalSinceReferenceDate: first.timeIntervalSinceReferenceDate.nextDown), in: .gmt) == nil)
        #expect(OahuDay(end, in: .gmt) == nil)
        #expect(
            OahuDay(Date(timeIntervalSinceReferenceDate: end.timeIntervalSinceReferenceDate.nextDown), in: .gmt)
                == OahuDay(daysSince1970: latestDays))
        // A zone's offset moves the local day across the bounds.
        let east = try #require(TimeZone(secondsFromGMT: 3_600))
        let west = try #require(TimeZone(secondsFromGMT: -3_600))
        #expect(OahuDay(end.addingTimeInterval(-3_600), in: east) == nil)
        #expect(OahuDay(end.addingTimeInterval(-3_601), in: east) == OahuDay(daysSince1970: latestDays))
        #expect(OahuDay(end.addingTimeInterval(3_599), in: west) == OahuDay(daysSince1970: latestDays))
        #expect(OahuDay(first.addingTimeInterval(3_599), in: west) == nil)
        #expect(OahuDay(first.addingTimeInterval(3_600), in: west) == OahuDay(daysSince1970: earliestDays))
        for seconds in [Double.infinity, -.infinity, .nan, .greatestFiniteMagnitude, -.greatestFiniteMagnitude] {
            #expect(OahuDay(Date(timeIntervalSinceReferenceDate: seconds), in: .gmt) == nil)
        }
    }
}

struct TimeOfDayTests {
    @Test func onlyAClocksReadingsAreTimes() throws {
        #expect(OahuTime(hour: 24, minute: 0) == nil)
        #expect(OahuTime(hour: -1, minute: 0) == nil)
        #expect(OahuTime(hour: 0, minute: 60) == nil)
        #expect(OahuTime(hour: 0, minute: -1) == nil)
        #expect(OahuTime(hour: 0, minute: 0, second: 60) == nil)
        #expect(OahuTime(hour: 0, minute: 0, second: -1) == nil)
        #expect(OahuTime(hour: .max, minute: .max, second: .max) == nil)
        #expect(OahuTime(ticksSinceMidnight: -1) == nil)
        #expect(OahuTime(ticksSinceMidnight: latestTicks + 1) == nil)
        #expect(OahuTime(ticksSinceMidnight: .min) == nil)
        #expect(OahuTime(ticksSinceMidnight: .max) == nil)
        #expect(try time(0, 0).ticksSinceMidnight == 0)
        #expect(try time(9, 15).ticksSinceMidnight == 333_000_000_000)
        #expect(try time(12, 0).ticksSinceMidnight == 432_000_000_000)
        #expect(try time(23, 59, 59).ticksSinceMidnight == 863_990_000_000)
    }

    @Test func aTimeReadsAsItsComponents() throws {
        let latest = try #require(OahuTime(ticksSinceMidnight: latestTicks))
        #expect((latest.hour, latest.minute, latest.second) == (23, 59, 59))
        let midnight = try #require(OahuTime(ticksSinceMidnight: 0))
        #expect((midnight.hour, midnight.minute, midnight.second) == (0, 0, 0))
        let almostOne = try #require(OahuTime(ticksSinceMidnight: 35_999_999_999))
        #expect((almostOne.hour, almostOne.minute, almostOne.second) == (0, 59, 59))
        var random = SeededGenerator(state: 2)
        for _ in 0..<2_000 {
            let (hour, minute, second) =
                (Int.random(in: 0..<24, using: &random), Int.random(in: 0..<60, using: &random),
                    Int.random(in: 0..<60, using: &random))
            let part = Int64.random(in: 0..<10_000_000, using: &random)
            let whole = try time(hour, minute, second)
            let value = try #require(OahuTime(ticksSinceMidnight: whole.ticksSinceMidnight + part))
            #expect((value.hour, value.minute, value.second) == (hour, minute, second))
        }
    }

    @Test func timesOrderByTheirTicks() throws {
        #expect(try time(0, 0) < time(0, 0, 1))
        #expect(try time(9, 59, 59) < time(10, 0))
        #expect(try !(time(10, 0) < time(10, 0)))
        #expect(try #require(OahuTime(ticksSinceMidnight: latestTicks - 1)) < #require(OahuTime(ticksSinceMidnight: latestTicks)))
        #expect(try time(10, 0) == #require(OahuTime(ticksSinceMidnight: 360_000_000_000)))
    }

    @Test func aTimeRoundTripsThroughItsReadingOnTheReferenceDay() throws {
        var random = SeededGenerator(state: 3)
        let ticks: [Int64] = [0, 1, 2, 9_999_999, 10_000_000, 432_000_000_000, latestTicks - 1, latestTicks]
            + (0..<4_000).map { _ in Int64.random(in: 0...latestTicks, using: &random) }
        for count in ticks {
            let value = try #require(OahuTime(ticksSinceMidnight: count))
            // The earliest Date not before the tick: at or after it, and the Date before it is before the tick.
            let seconds = value.gmtDate.timeIntervalSinceReferenceDate
            #expect(exactTicks(seconds) >= count, "ticks \(count)")
            #expect(count == 0 || exactTicks(seconds.nextDown) < count, "ticks \(count)")
            if count.isMultiple(of: 10_000_000) { #expect(seconds == Double(count / 10_000_000)) }
            #expect(OahuTime(value.gmtDate, in: .gmt) == value, "ticks \(count)")
            // The instant just before a tick's reading is in the tick before.
            let before = Date(timeIntervalSinceReferenceDate: value.gmtDate.timeIntervalSinceReferenceDate.nextDown)
            #expect(
                OahuTime(before, in: .gmt) == OahuTime(ticksSinceMidnight: count == 0 ? latestTicks : count - 1),
                "before ticks \(count)")
        }
    }

    @Test func aPartOfATickRoundsTowardsMidnight() throws {
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 0.99e-7), in: .gmt)?.ticksSinceMidnight == 0)
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 1.99e-7), in: .gmt)?.ticksSinceMidnight == 1)
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: -0.01e-7), in: .gmt)?.ticksSinceMidnight == latestTicks)
        #expect(
            OahuTime(Date(timeIntervalSinceReferenceDate: 86_400.0.nextDown), in: .gmt)?.ticksSinceMidnight
                == latestTicks)
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 86_400), in: .gmt)?.ticksSinceMidnight == 0)
        let local = try zone("Asia/Kolkata")
        #expect(
            OahuTime(Date(timeIntervalSinceReferenceDate: -19_800 + 12.34567899), in: local)?.ticksSinceMidnight
                == 123_456_789)
    }

    @Test func aDateIsTheReadingTheZonesClocksShow() throws {
        let beirut = try zone("Asia/Beirut")
        #expect(OahuTime(try instant("2023-03-25T21:59:59Z"), in: beirut) == (try time(23, 59, 59)))
        #expect(OahuTime(try instant("2023-03-25T22:00:00Z"), in: beirut) == (try time(1, 0)))
        #expect(OahuTime(try instant("2023-03-25T22:30:00Z"), in: beirut) == (try time(1, 30)))
        let santiago = try zone("America/Santiago")
        #expect(OahuTime(try instant("2022-09-11T03:30:00Z"), in: santiago) == (try time(23, 30)))
        #expect(OahuTime(try instant("2022-09-11T04:00:00Z"), in: santiago) == (try time(1, 0)))
        let newYork = try zone("America/New_York")
        #expect(OahuTime(try instant("2026-03-08T06:59:59Z"), in: newYork) == (try time(1, 59, 59)))
        #expect(OahuTime(try instant("2026-03-08T07:00:00Z"), in: newYork) == (try time(3, 0)))
        let apia = try zone("Pacific/Apia")
        #expect(OahuTime(try instant("2011-12-30T09:59:59Z"), in: apia) == (try time(23, 59, 59)))
        #expect(OahuTime(try instant("2011-12-30T10:00:00Z"), in: apia) == (try time(0, 0)))
        #expect(OahuTime(try instant("2011-12-30T10:30:00Z"), in: apia) == (try time(0, 30)))
    }

    @Test func onlyANonFiniteDateIsNoTime() throws {
        for seconds in [Double.infinity, -.infinity, .nan] {
            #expect(OahuTime(Date(timeIntervalSinceReferenceDate: seconds), in: .gmt) == nil)
        }
        // Far outside the days a time of day is still the reading of the clock.
        let east = try #require(TimeZone(secondsFromGMT: 3_600))
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 1e15), in: .gmt) == (try time(1, 46, 40)))
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 1e15 + 0.5), in: east) == OahuTime(ticksSinceMidnight: 100_005_000_000))
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: -1e15), in: .gmt) == (try time(22, 13, 20)))
        for seconds in [Double.greatestFiniteMagnitude, -.greatestFiniteMagnitude, 0x1p46, -0x1p46, 0x1p46.nextDown] {
            let value = OahuTime(Date(timeIntervalSinceReferenceDate: seconds), in: east)
            #expect(value != nil, "\(seconds)")
        }
    }
}

struct DayAndTimeOracleTests {
    // After 1582-10-15 Foundation's Gregorian calendar is the proleptic one, so it can check both types.
    @Test func dayAndTimeAgreeWithFoundationsGregorianCalendar() throws {
        let zones = try [
            "GMT", "America/New_York", "America/Santiago", "America/St_Johns", "Asia/Beirut", "Asia/Kathmandu",
            "Australia/Lord_Howe", "Europe/London", "Pacific/Apia", "Pacific/Chatham", "Pacific/Kiritimati",
        ].map(zone)
        // 1582-10-16 to 9999-12-30, a day inside the bounds, so every zone's local day is a valid day.
        let lowest = Int64(try day(1582, 10, 16).gmtDate.timeIntervalSinceReferenceDate)
        let highest = Int64(try day(9999, 12, 30).gmtDate.timeIntervalSinceReferenceDate)
        var random = SeededGenerator(state: 4)
        var failures: [String] = []
        for index in 0..<4_000 where failures.count < 10 {
            let zone = zones[index % zones.count]
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = zone
            let date = Date(timeIntervalSinceReferenceDate: Double(Int64.random(in: lowest...highest, using: &random)))
            let parts = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
            guard let localDay = OahuDay(date, in: zone), let localTime = OahuTime(date, in: zone) else {
                failures.append("\(date) in \(zone.identifier) is no day or time")
                continue
            }
            let ours = [localDay.year, localDay.month, localDay.day, localTime.hour, localTime.minute, localTime.second]
            let theirs = [parts.year, parts.month, parts.day, parts.hour, parts.minute, parts.second]
            if ours != theirs.map({ $0 ?? -1 }) || localTime.ticksSinceMidnight % 10_000_000 != 0 {
                failures.append("\(date) in \(zone.identifier): \(ours), Foundation \(theirs)")
            }
        }
        #expect(failures.isEmpty, "\(failures)")
        // And each day's components, in GMT.
        for _ in 0..<4_000 {
            let value = OahuDay(
                unchecked: Int32.random(
                    in: Int32(lowest / 86_400 + 11_323)...Int32(highest / 86_400 + 11_323), using: &random))
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = .gmt
            let parts = calendar.dateComponents([.year, .month, .day, .hour], from: value.gmtDate)
            #expect([parts.year, parts.month, parts.day, parts.hour] == [value.year, value.month, value.day, 0])
        }
    }
}

/// The ticks of the exact local reading of `seconds` since 2001, `offset` seconds ahead of GMT, rounded down, from
/// 0 to 863,999,999,999. Integer arithmetic only: a Double is an integer times a power of two.
private func exactTicks(_ seconds: Double, offset: Int = 0) -> Int64 {
    let day: UInt64 = 864_000_000_000
    let offsetTicks = Int64(offset) * 10_000_000
    func reduce(_ value: Int64) -> Int64 { (value % Int64(day) + Int64(day)) % Int64(day) }
    guard seconds != 0 else { return reduce(offsetTicks) }
    let normal = seconds.exponentBitPattern != 0
    let significand = seconds.significandBitPattern | (normal ? 1 << 52 : 0)
    let exponent = (normal ? Int(seconds.exponentBitPattern) : 1) - 1075
    let negative = seconds < 0
    let magnitude: Int64
    if exponent >= 0 {
        // Whole seconds: the significand times 2^exponent, modulo a day.
        var power: UInt64 = 1
        for _ in 0..<exponent { power = power * 2 % 86_400 }
        magnitude = Int64(significand % 86_400 * power % 86_400) * 10_000_000
    } else {
        // The ticks are significand * 10^7 / 2^shift: a 128-bit product shifted right, rounded away from zero for a
        // negative value, so that its negation is the floor.
        let shift = -exponent
        let (high, low) = significand.multipliedFullWidth(by: 10_000_000)
        var quotient: (high: UInt64, low: UInt64)
        var inexact: Bool
        if shift >= 128 {
            quotient = (0, 0)
            inexact = true
        } else if shift >= 64 {
            let rest = shift - 64
            quotient = (0, rest == 0 ? high : high >> rest)
            inexact = low != 0 || (rest > 0 && high & ((1 << rest) - 1) != 0)
        } else {
            quotient = (high >> shift, (low >> shift) | (high << (64 - shift)))
            inexact = low & ((1 << shift) - 1) != 0
        }
        if negative && inexact {
            let (sum, carry) = quotient.low.addingReportingOverflow(1)
            quotient = (quotient.high + (carry ? 1 : 0), sum)
        }
        magnitude = Int64(day.dividingFullWidth((quotient.high % day, quotient.low)).remainder)
    }
    return reduce((negative ? -magnitude : magnitude) + offsetTicks)
}

struct ExactReadingTests {
    @Test func theOracleReadsKnownValues() {
        #expect(exactTicks(0) == 0)
        #expect(exactTicks(0.5) == 5_000_000)
        #expect(exactTicks(-0.5) == 863_995_000_000)
        #expect(exactTicks(-1e-20) == latestTicks)
        #expect(exactTicks(-5e-324) == latestTicks)
        #expect(exactTicks(5e-324) == 0)
        #expect(exactTicks(86_400) == 0)
        #expect(exactTicks(90_000, offset: -3_600) == 0)
        #expect(exactTicks(0x1p60) == Int64((1 << 60) % 86_400) * 10_000_000)
        #expect(exactTicks(-0x1p60) == reduceDay(-Int64((1 << 60) % 86_400) * 10_000_000))
    }

    // Reported by review: a Date rebuilt near the value is coarser than a tick.
    @Test func theReadingIsTheExactOneRoundedDown() throws {
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 794_646_000.0000005), in: .gmt)?.ticksSinceMidnight == 252_000_000_004)
        let near = 800_000_000.0.nextUp.nextUp.nextUp
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: near), in: .gmt)?.ticksSinceMidnight == 224_000_000_003)
        let west = try #require(TimeZone(secondsFromGMT: -3_600))
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: 0.000000200001), in: west)?.ticksSinceMidnight == 828_000_000_002)
    }

    @Test func theReadingAgreesWithTheExactOracle() throws {
        let offsets = [0, 3_600, -3_600, 19_800, -12_600, 20_700, 50_400, -43_200, -34_200]
        var random = SeededGenerator(state: 5)
        var dates: [Double] = [-1e-20, -5e-324, 5e-324, -Double.leastNormalMagnitude, 1e-20, 0, -0.0, 1e300, -1e300,
                               .greatestFiniteMagnitude, -.greatestFiniteMagnitude, 0x1p53, -0x1p53, 0x1p53.nextUp]
        for _ in 0..<1_000 {
            dates.append(Double.random(in: -100_000...100_000, using: &random))
            dates.append(Double.random(in: 700_000_000...900_000_000, using: &random))
            dates.append(Double.random(in: -63_000_000_000...0, using: &random))
            dates.append(-Double.random(in: 0...1, using: &random) * 0x1p-60)
            dates.append(Double.random(in: 0x1p53...0x1p70, using: &random) * (Bool.random(using: &random) ? 1 : -1))
            let whole = Double(Int.random(in: -1_000_000_000...1_000_000_000, using: &random))
            dates.append(Bool.random(using: &random) ? whole.nextDown : whole.nextUp)
        }
        var failures: [String] = []
        for (index, seconds) in dates.enumerated() where failures.count < 10 {
            let offset = offsets[index % offsets.count]
            let zone = try #require(TimeZone(secondsFromGMT: offset))
            let expected = exactTicks(seconds, offset: offset)
            let actual = OahuTime(Date(timeIntervalSinceReferenceDate: seconds), in: zone)?.ticksSinceMidnight
            if actual != expected { failures.append("\(seconds) at \(offset): \(String(describing: actual)), exactly \(expected)") }
        }
        #expect(failures.isEmpty, "\(failures)")
    }

    @Test func theLastTickOfADayNeverBecomesMidnight() throws {
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: -1e-20), in: .gmt)?.ticksSinceMidnight == latestTicks)
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: -5e-324), in: .gmt)?.ticksSinceMidnight == latestTicks)
        let east = try #require(TimeZone(secondsFromGMT: 3_600))
        #expect(OahuTime(Date(timeIntervalSinceReferenceDate: -3_600 - 1e-12), in: east)?.ticksSinceMidnight == latestTicks)
        var random = SeededGenerator(state: 6)
        for _ in 0..<2_000 {
            let midnight = Double(Int.random(in: -700_000...3_000_000, using: &random)) * 86_400
            let ticks = OahuTime(Date(timeIntervalSinceReferenceDate: midnight.nextDown), in: .gmt)?.ticksSinceMidnight
            #expect(ticks.map { $0 >= 863_999_990_000 } == true, "\(midnight)")
        }
    }

    /// A transition at `instant`, from `before` seconds ahead of GMT to `after`; the days the clocks show just before
    /// and from it.
    @Test(arguments: [
        ("America/New_York", "2026-03-08T07:00:00Z", -18_000, -14_400, (2026, 3, 8), (2026, 3, 8)),
        ("America/New_York", "2026-11-01T06:00:00Z", -14_400, -18_000, (2026, 11, 1), (2026, 11, 1)),
        ("Pacific/Apia", "2011-12-30T10:00:00Z", -36_000, 50_400, (2011, 12, 29), (2011, 12, 31)),
        // Foundation answers Apia's offset for a date within about 100 ns before a transition as after it, and this
        // transition, unlike the skipped day's, moves the clocks by an hour, not a whole day.
        ("Pacific/Apia", "2010-09-26T11:00:00Z", -39_600, -36_000, (2010, 9, 25), (2010, 9, 26)),
        ("Asia/Beirut", "2023-03-25T22:00:00Z", 7_200, 10_800, (2023, 3, 25), (2023, 3, 26)),
    ])
    func aTransitionTakesEffectAtItsWholeSecond(
        _ identifier: String, _ at: String, _ before: Int, _ after: Int, _ dayBefore: (Int, Int, Int),
        _ dayAfter: (Int, Int, Int)
    ) throws {
        let zone = try zone(identifier)
        let seconds = try instant(at).timeIntervalSinceReferenceDate
        for (date, offset, expectedDay) in [
            (seconds.nextDown, before, dayBefore), (seconds - 0.5, before, dayBefore), (seconds, after, dayAfter),
            (seconds.nextUp, after, dayAfter),
        ] {
            let value = Date(timeIntervalSinceReferenceDate: date)
            #expect(OahuTime(value, in: zone)?.ticksSinceMidnight == exactTicks(date, offset: offset), "\(date)")
            #expect(OahuDay(value, in: zone) == (try day(expectedDay.0, expectedDay.1, expectedDay.2)), "\(date)")
        }
    }
}

private func reduceDay(_ ticks: Int64) -> Int64 {
    (ticks % 864_000_000_000 + 864_000_000_000) % 864_000_000_000
}
