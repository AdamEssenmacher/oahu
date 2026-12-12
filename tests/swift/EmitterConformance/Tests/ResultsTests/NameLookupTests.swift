import OahuRuntime
@testable import Results
import Testing

// A client of a module named Results, which declares a type Results, a record Error and a union Result with a case
// Error. Here the module's names hide the standard library's Error and Result, as they hide them in an app's code,
// and the client writes them bare.
struct NameLookupTests {
    @Test func aClientBuildsTheCaseThatHoldsTheRecordAndReadsItBack() throws {
        let value = Result.failed(cause: Error(message: "disk"), all: Results(count: 1))

        let bytes = try OahuWriter.encode { (writer: inout OahuWriter) throws(OahuWriteError) in
            try Result._write(&writer, value)
        }
        var reader = OahuReader(bytes)
        let back = try Result._read(&reader)
        try reader.ensureEnd()

        #expect(back == value)
        guard case let .failed(cause, all) = back else {
            Issue.record("Read \(back), expected the case failed")
            return
        }
        let message: Swift.String = cause.message
        #expect(message == "disk")
        #expect(all.count == 1)
    }

    // The case named as the record is the union's, and the record is still the module's type.
    @Test func theCaseNamedErrorIsNotTheRecord() throws {
        let value = Result.error(code: 7)
        let bytes = try OahuWriter.encode { (writer: inout OahuWriter) throws(OahuWriteError) in
            try Result._write(&writer, value)
        }
        #expect(bytes == [0x00, 0x0e])
        let record: Error = Error(message: "")
        #expect(record.message.isEmpty)
    }
}
