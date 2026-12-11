import OahuRuntime
import Testing

/// Reads `levels` records, each a `true` and then the next record, and runs `innermost` inside the last one.
private func readChain(
    _ reader: inout OahuReader, levels: Int,
    innermost: (inout OahuReader) throws(OahuFormatError) -> Void = { _ throws(OahuFormatError) in }
) throws(OahuFormatError) {
    guard levels > 0 else { return try innermost(&reader) }
    try reader.nested { reader throws(OahuFormatError) in
        #expect(try reader.readBool())
        try readChain(&reader, levels: levels - 1, innermost: innermost)
    }
}

/// The bytes of `levels` such records.
private func chain(_ levels: Int) -> [UInt8] {
    Array(repeating: 1, count: levels)
}

/// A codec can save a copy of the reader and restore it. The copy brings back its offset but not its depth.
struct ReaderRestoreTests {
    @Test func restoringACopyInsideNestedLeavesTheDepthBalanced() throws {
        func restoreThenRead(_ levels: Int) throws(OahuFormatError) {
            var reader = OahuReader(chain(levels))
            let saved = reader
            try reader.nested { reader throws(OahuFormatError) in reader = saved }
            try readChain(&reader, levels: levels)
            try reader.ensureEnd()
        }
        try restoreThenRead(64)
        // Without the restore, the same read is refused. A restore must not leave the depth at -1 to allow it.
        let control = rejection(chain(65)) { reader throws(OahuFormatError) in try readChain(&reader, levels: 65) }
        #expect(control?.error.reason == .tooDeep)
        let failure = rejection(chain(65)) { reader throws(OahuFormatError) in
            let saved = reader
            try reader.nested { reader throws(OahuFormatError) in reader = saved }
            try readChain(&reader, levels: 65)
        }
        #expect(failure?.error.reason == .tooDeep)
        #expect(failure?.error.offset == 64)
        #expect(failure?.remaining == 1)
    }

    @Test func restoringAShallowerCopyAtTheDepthLimitCannotGoDeeper() throws {
        let failure = rejection(chain(64) + [1]) { reader throws(OahuFormatError) in
            let saved = reader
            try readChain(&reader, levels: 64) { reader throws(OahuFormatError) in
                reader = saved
                try reader.nested { _ throws(OahuFormatError) -> Void in Issue.record("Read a record at depth 65.") }
            }
        }
        #expect(failure?.error.reason == .tooDeep)
        #expect(failure?.error.offset == 0)
    }

    @Test func swappingInAnotherReaderInsideNestedLeavesBothDepthsBalanced() throws {
        var reader = OahuReader(chain(64))
        var other = OahuReader(chain(64))
        try reader.nested { reader throws(OahuFormatError) in swap(&reader, &other) }
        swap(&reader, &other)
        for var each in [reader, other] {
            try readChain(&each, levels: 64)
            try each.ensureEnd()
        }
    }
}
