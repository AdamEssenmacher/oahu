import Foundation
@testable import EmitterVectors
import OahuRuntime
import Testing

// The hostile names of the Names contract, used from a client: its types named String, Date, Data, Duration, Array, Error,
// Result, Color, Bool, Int32, Int64, Double, the protocols every generated type conforms to and the runtime's types
// hide those here, so this file names the standard library's, Foundation's and the runtime's with their module, as
// generated code does, and the contract's bare.

private func roundTrip<Value: Swift.Equatable>(
    _ value: Value,
    _ read: (inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Value,
    _ write: (inout OahuRuntime.OahuWriter, Value) throws(OahuRuntime.OahuWriteError) -> Void
) throws -> Value {
    let bytes = try OahuRuntime.OahuWriter.encode { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
        try write(&writer, value)
    }
    var reader = OahuRuntime.OahuReader(bytes)
    let back = try read(&reader)
    try reader.ensureEnd()
    return back
}

private func rewritten<Value>(
    _ bytes: [UInt8],
    _ read: (inout OahuRuntime.OahuReader) throws(OahuRuntime.OahuFormatError) -> Value,
    _ write: (inout OahuRuntime.OahuWriter, Value) throws(OahuRuntime.OahuWriteError) -> Void
) throws -> [UInt8] {
    var reader = OahuRuntime.OahuReader(bytes)
    let value = try read(&reader)
    try reader.ensureEnd()
    return try OahuRuntime.OahuWriter.encode { (writer: inout OahuRuntime.OahuWriter) throws(OahuRuntime.OahuWriteError) in
        try write(&writer, value)
    }
}

struct NamesTests {
    // A case named as a keyword, with a payload labelled self: built, read back and switched over.
    @Test func anEscapedCaseRoundTripsAndIsMatched() throws {
        let value = Result.default(took: .milliseconds(1500), self: true)
        let back = try roundTrip(value, Result._read, Result._write)

        #expect(back == value)
        switch back {
        case let .default(took, isSelf):
            #expect(took == .milliseconds(1500))
            #expect(isSelf)
        case .error, .failed:
            Issue.record("Read \(back), expected the case default")
        }
    }

    @Test func typesNamedAsTheStandardLibrarysRoundTrip() throws {
        let text = String(value: "outer", text: [String(value: "inner", text: nil)])
        #expect(try roundTrip(text, String._read, String._write) == text)

        let moment = Date(at: Foundation.Date(timeIntervalSince1970: 1), took: .long, span: .seconds(2))
        let failed = Result.failed(cause: Error(message: "disk"), all: Array(items: [1, 2], nested: [[moment], nil]))
        #expect(try roundTrip(failed, Result._read, Result._write) == failed)

        let numbers = Numbers(flag: .no, small: Int32(value: -1), big: Int64(value: Swift.Int64.max), ratio: Double(value: 0.5))
        #expect(try roundTrip(numbers, Numbers._read, Numbers._write) == numbers)

        let conformances = Conformances(
            equal: Equatable(value: true), hash: Hashable(value: false), send: Sendable(value: true), all: .one,
            identity: Identifiable(value: false))
        #expect(try roundTrip(conformances, Conformances._read, Conformances._write) == conformances)

        let kind = Type(type: 3, protocol: .protocol)
        #expect(try roundTrip(kind, Type._read, Type._write) == kind)
        #expect(Protocol.allCases == [.type, .protocol])
    }

    // A record named Data holds Foundation's: a value, a nullable one and a list, each read into a Data of its own.
    @Test func aTypeNamedAsFoundationsDataHoldsFoundationsData() throws {
        let blob = Data(content: Foundation.Data([1, 2]), maybe: nil, parts: [Foundation.Data(), Foundation.Data([0xff])])
        let content: Foundation.Data = blob.content
        #expect(content.count == 2)
        #expect(try roundTrip(blob, Data._read, Data._write) == blob)

        var present = blob
        present.maybe = Foundation.Data([9])
        #expect(try roundTrip(present, Data._read, Data._write) == present)
        #expect(try rewritten([0x02, 0x01, 0x02, 0x01, 0x01, 0x09, 0x02, 0x00, 0x01, 0xff], Data._read, Data._write)
            == [0x02, 0x01, 0x02, 0x01, 0x01, 0x09, 0x02, 0x00, 0x01, 0xff])
    }

    @Test func typesNamedAsTheRuntimesRoundTrip() throws {
        let color = Color(fill: OahuRuntime.OahuColor(red: 1, green: 2, blue: 3, alpha: 4), border: .green)
        #expect(try roundTrip(color, Color._read, Color._write) == color)

        let reading = OahuReader.some(
            next: OahuReader.none, writer: OahuWriter(error: .truncated, refusal: .refused))
        #expect(try roundTrip(reading, OahuReader._read, OahuReader._write) == reading)

        let runtime = Runtime(
            rows: [OahuKeyedRow(key: "a", id2: 1)], key: OahuKey(value: "k"),
            held: OahuIndirect(next: OahuIndirect(next: nil)))
        #expect(try roundTrip(runtime, Runtime._read, Runtime._write) == runtime)
        #expect(runtime.rows[0].id == OahuRuntime.OahuKey("a"))
    }

    // A keyed union whose cases hold the contract's ID, which a row's scope hides behind Identifiable's.
    @Test func aRowHoldsTheContractsID() throws {
        let rows = [
            Preview.card(key: "c", owner: ID(number: 1), others: [ID(number: 2)]),
            Preview.header(key: "h", maybe: nil),
        ]
        for row in rows {
            #expect(try roundTrip(row, Preview._read, Preview._write) == row)
        }
        #expect(rows.map(\.key) == ["c", "h"])
        let owner: ID = ID(number: 1)
        #expect(owner.number == 1)
    }

    // A member named as one Swift gives every generated type, read with the type that chooses it.
    @Test func membersNamedAsAConformancesAreReadByType() throws {
        let same = Same(hashValue: "field", hash: "h", description: "d")
        let field: Swift.String = same.hashValue
        #expect(field == "field")
        #expect(try roundTrip(same, Same._read, Same._write) == same)

        let all: [Choice] = Choice.allCases
        #expect(all == [.allCases, .hashValue, .default])
        for choice in all {
            #expect(try roundTrip(choice, Choice._read, Choice._write) == choice)
        }
    }

    // Every keyword but self as an enum member, a record's field and a union's case with a field of that name.
    @Test func everyKeywordRoundTrips() throws {
        for word in Keyword.allCases {
            #expect(try roundTrip(word, Keyword._read, Keyword._write) == word)
        }
        #expect(Keyword.allCases.count == 51)

        // Each field its own number, so that fields written in the wrong order would not round-trip.
        let fields = (0..<51).map { [UInt8($0 * 2)] }.flatMap { $0 }
        #expect(try rewritten(fields, Keywords._read, Keywords._write) == fields)

        for index in 0..<51 {
            let bytes: [UInt8] = [UInt8(index), UInt8(index * 2)]
            #expect(try rewritten(bytes, Cases._read, Cases._write) == bytes, "Case \(index)")
        }
        let escaped = Cases.default(default: 3)
        guard case let .default(value) = try roundTrip(escaped, Cases._read, Cases._write) else {
            Issue.record("Expected the case default")
            return
        }
        #expect(value == 3)
    }
}
