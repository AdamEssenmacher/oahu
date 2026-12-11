import Foundation
import OahuRuntime
import Testing

struct TimeTests {
    private func writtenMilliseconds(_ date: Date) throws -> Int64 {
        var writer = OahuWriter()
        try writer.writeInstant(date)
        return try writer.withUnsafeBytes { Array($0) }.withUnsafeBytes { bytes in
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
        var writer = OahuWriter()
        writer.writeLong(milliseconds)
        try writer.withUnsafeBytes { Array($0) }.withUnsafeBytes { bytes in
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
            var writer = OahuWriter()
            writer.writeBool(true)
            #expect(throws: OahuWriteError.instantOutOfRange) {
                try writer.writeInstant(Date(timeIntervalSinceReferenceDate: seconds))
            }
            try writer.writeInstant(first)
            #expect(throws: OahuWriteError.instantOutOfRange) { try writer.withUnsafeBytes { Array($0) } }
        }

        var writer = OahuWriter()
        writer.writeBool(true)
        try writer.writeInstant(first)
        writer.writeDurationTicks(.min)
        try writer.withUnsafeBytes { Array($0) }.withUnsafeBytes { bytes in
            var reader = OahuReader(bytes)
            #expect(try reader.readBool())
            #expect(try reader.readInstant() == first)
            #expect(try reader.readDurationTicks() == .min)
            try reader.ensureEnd()
        }
    }
}
