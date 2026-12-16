import Foundation
import OahuRuntime
import Testing

struct TimeTests {
    private func writtenMilliseconds(_ date: Date) throws -> Int64 {
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            try writer.writeInstant(date)
        }
        return try message.withUnsafeBytes { bytes in
            var reader = OahuReader(bytes)
            let milliseconds = try reader.readLong()
            try reader.ensureEnd()
            return milliseconds
        }
    }

    @Test(arguments: [
        Int64(-62_135_596_799_999), -1, 0, 1, 978_307_199_999, 978_307_200_000,
        978_307_200_001, 1_762_095_600_123, 253_402_300_799_999,
    ])
    func datesImmediatelyAroundADecodedMillisecond(_ milliseconds: Int64) throws {
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeLong(milliseconds)
        }
        try message.withUnsafeBytes { bytes in
            var reader = OahuReader(bytes)
            let date = try reader.readInstant()
            let seconds = date.timeIntervalSinceReferenceDate
            #expect(try writtenMilliseconds(date) == milliseconds)
            #expect(try writtenMilliseconds(Date(timeIntervalSinceReferenceDate: seconds.nextDown)) == milliseconds - 1)
            #expect(try writtenMilliseconds(Date(timeIntervalSinceReferenceDate: seconds.nextUp)) == milliseconds)
        }
    }

    @Test func fractionalDatesRoundTowardTheEarlierMillisecond() throws {
        #expect(try writtenMilliseconds(Date(timeIntervalSince1970: -0.0005)) == -1)
        #expect(try writtenMilliseconds(Date(timeIntervalSince1970: 0.0009)) == 0)
        let end = Date(timeIntervalSince1970: 253_402_300_800)
        #expect(
            try writtenMilliseconds(Date(timeIntervalSinceReferenceDate: end.timeIntervalSinceReferenceDate.nextDown))
                == 253_402_300_799_999)
    }

    @Test func invalidDatesAreRefusedAndStopTheMessage() throws {
        let first = Date(timeIntervalSince1970: -62_135_596_800)
        let end = Date(timeIntervalSince1970: 253_402_300_800)
        for seconds in [
            first.timeIntervalSinceReferenceDate.nextDown, end.timeIntervalSinceReferenceDate,
            .infinity, -.infinity, .nan, .greatestFiniteMagnitude, -.greatestFiniteMagnitude,
        ] {
            let encoded = Result { () throws(OahuWriteError) in
                try OahuWriter.encode { writer throws(OahuWriteError) in
                    writer.writeBool(true)
                    #expect(throws: OahuWriteError.instantOutOfRange) {
                        try writer.writeInstant(Date(timeIntervalSinceReferenceDate: seconds))
                    }
                    try writer.writeInstant(first)
                }
            }
            #expect(throws: OahuWriteError.instantOutOfRange) { try encoded.get() }
        }

        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeBool(true)
            try writer.writeInstant(first)
            writer.writeDurationTicks(.min)
        }
        try message.withUnsafeBytes { bytes in
            var reader = OahuReader(bytes)
            #expect(try reader.readBool())
            #expect(try reader.readInstant() == first)
            #expect(try reader.readDurationTicks() == .min)
            try reader.ensureEnd()
        }
    }

    @Test func daysAndTimesOfDayAreWrittenAsTheirCounts() throws {
        guard let day = OahuDay(year: 2024, month: 2, day: 29), let time = OahuTime(hour: 9, minute: 15) else {
            Issue.record("2024-02-29 and 09:15 are valid")
            return
        }
        let message = try OahuWriter.encode { writer throws(OahuWriteError) in
            writer.writeDay(day)
            writer.writeTime(time)
        }
        #expect(message == [0x8c, 0xb5, 0x02, 0x80, 0x88, 0xc6, 0x85, 0xb1, 0x13])
        var reader = OahuReader(message)
        #expect(try reader.readDay() == day)
        #expect(try reader.readTime() == time)
        try reader.ensureEnd()
    }

    // Each field follows a boolean, so the offset of its start is 1.
    @Test(arguments: [
        ([UInt8(1), 0xf5, 0xe4, 0x57], OahuFormatError.Reason.dayOutOfRange),
        ([1, 0xc2, 0x82, 0xe6, 0x02], .dayOutOfRange),
        ([1, 0xff, 0xff, 0xff, 0xff, 0x0f], .dayOutOfRange),
        ([1, 0x80, 0x80, 0x80, 0x80, 0x10], .intOverflow),
        ([1, 0x8c, 0xb5], .truncatedVarUInt),
    ])
    func aRejectedDayLeavesTheReaderAtItsStart(_ bytes: [UInt8], _ reason: OahuFormatError.Reason) throws {
        var reader = OahuReader(bytes)
        #expect(try reader.readBool())
        do throws(OahuFormatError) {
            _ = try reader.readDay()
            Issue.record("Accepted \(bytes) as a day")
        } catch {
            #expect(error.reason == reason)
            #expect(error.offset == 1)
            #expect(reader.remaining == bytes.count - 1)
        }
    }

    @Test(arguments: [
        ([UInt8(1), 0x01], OahuFormatError.Reason.timeOutOfRange),
        ([1, 0x80, 0x80, 0xce, 0xa6, 0xa5, 0x32], .timeOutOfRange),
        ([1, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x01], .timeOutOfRange),
        ([1, 0x80, 0x88, 0xc6], .truncatedVarUInt),
    ])
    func aRejectedTimeLeavesTheReaderAtItsStart(_ bytes: [UInt8], _ reason: OahuFormatError.Reason) throws {
        var reader = OahuReader(bytes)
        #expect(try reader.readBool())
        do throws(OahuFormatError) {
            _ = try reader.readTime()
            Issue.record("Accepted \(bytes) as a time of day")
        } catch {
            #expect(error.reason == reason)
            #expect(error.offset == 1)
            #expect(reader.remaining == bytes.count - 1)
        }
    }

    @Test func theBoundsAreReadAndWritten() throws {
        let bounds: [[UInt8]] = [[0xf3, 0xe4, 0x57], [0xc0, 0x82, 0xe6, 0x02]]
        for bytes in bounds {
            var reader = OahuReader(bytes)
            let day = try reader.readDay()
            try reader.ensureEnd()
            #expect(try OahuWriter.encode { writer throws(OahuWriteError) in writer.writeDay(day) } == bytes)
        }
        for bytes in [[0x00], [0xfe, 0xff, 0xcd, 0xa6, 0xa5, 0x32]] as [[UInt8]] {
            var reader = OahuReader(bytes)
            let time = try reader.readTime()
            try reader.ensureEnd()
            #expect(try OahuWriter.encode { writer throws(OahuWriteError) in writer.writeTime(time) } == bytes)
        }
    }
}
