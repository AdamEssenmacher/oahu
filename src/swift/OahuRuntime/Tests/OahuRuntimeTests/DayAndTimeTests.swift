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
            #expect(value.gmtDate == Date(timeIntervalSinceReferenceDate: Double(count) / 10_000_000))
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
