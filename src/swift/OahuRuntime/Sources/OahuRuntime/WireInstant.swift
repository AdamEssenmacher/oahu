import Foundation

enum WireInstant {
    static let range: ClosedRange<Int64> = -62_135_596_800_000...253_402_300_799_999
    // Date stores seconds since 2001. Subtract the epoch difference while it is still an integer.
    private static let referenceMilliseconds: Int64 = 978_307_200_000

    static func date(_ milliseconds: Int64) -> Date {
        Date(timeIntervalSinceReferenceDate: Double(milliseconds - referenceMilliseconds) / 1_000)
    }

    static func milliseconds(_ value: Date) throws(OahuWriteError) -> Int64 {
        let seconds = value.timeIntervalSinceReferenceDate
        guard seconds.isFinite, value >= date(range.lowerBound), value < date(range.upperBound + 1) else {
            throw OahuWriteError.instantOutOfRange
        }
        let nearest = Int64((seconds * 1_000).rounded()) + referenceMilliseconds
        // Scaling seconds can round onto a millisecond boundary from either side. Compare in
        // Date's own representation so a decoded instant and its predecessor stay distinct.
        return value < date(nearest) ? nearest - 1 : nearest
    }
}
