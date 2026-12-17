@testable import OahuSwiftUI
import Testing

/// The text functions behind a key typed during a hold, as tables of cases: each row is a label, the inputs and what
/// is expected. Offsets and lengths count characters (graphemes), so the rows with emoji and combining marks check
/// that no replacement splits one.
struct TextDifferenceTests {
    struct Affixes: CustomTestStringConvertible, Sendable {
        let label: String
        let x: String
        let y: String
        let prefix: Int
        let suffix: Int
        var testDescription: String { label }
    }

    static let affixes: [Affixes] = [
        .init(label: "equal texts", x: "abc", y: "abc", prefix: 3, suffix: 0),
        .init(label: "both empty", x: "", y: "", prefix: 0, suffix: 0),
        .init(label: "x empty", x: "", y: "ab", prefix: 0, suffix: 0),
        .init(label: "x a prefix of y", x: "ab", y: "abc", prefix: 2, suffix: 0),
        .init(label: "y a prefix of x", x: "abc", y: "ab", prefix: 2, suffix: 0),
        .init(label: "the suffix does not overlap the prefix", x: "aa", y: "a", prefix: 1, suffix: 0),
        .init(label: "one character replaced", x: "abcd", y: "aXd", prefix: 1, suffix: 1),
        .init(label: "a refused digit", x: "ab1c", y: "abc", prefix: 2, suffix: 1),
        .init(label: "an emoji and the same emoji with a skin tone", x: "a👍🏽b", y: "a👍b", prefix: 1, suffix: 1),
        .init(label: "a family emoji and a shorter one", x: "👨‍👩‍👧x", y: "👨‍👩x", prefix: 0, suffix: 1),
        .init(label: "a letter with a combining mark and without", x: "e\u{301}x", y: "ex", prefix: 0, suffix: 1),
        .init(label: "a combining mark in the common prefix", x: "e\u{301}a", y: "e\u{301}b", prefix: 1, suffix: 0),
    ]

    @Test(arguments: affixes)
    func theCommonPrefixAndTheSuffixThatDoesNotOverlapIt(_ row: Affixes) {
        let found = TextDifference.affixes(Array(row.x), Array(row.y))
        #expect(found.prefix == row.prefix)
        #expect(found.suffix == row.suffix)
    }

    struct Map: CustomTestStringConvertible, Sendable {
        let label: String
        let offset: Int
        let x: String
        let y: String
        let mapped: Int
        /// Whether the edit was refused, the model settling on the value it held before; nil for both.
        var refused: Bool?
        var testDescription: String { label }
    }

    static let maps: [Map] = [
        .init(label: "equal texts, start", offset: 0, x: "abc", y: "abc", mapped: 0),
        .init(label: "equal texts, end", offset: 3, x: "abc", y: "abc", mapped: 3),
        .init(label: "empty x, the added text comes before the offset", offset: 0, x: "", y: "ab", mapped: 2),
        .init(label: "in the prefix", offset: 1, x: "ab1", y: "ab", mapped: 1),
        .init(label: "at the end of the prefix", offset: 2, x: "ab1", y: "ab", mapped: 2),
        .init(label: "at the start of the suffix", offset: 3, x: "ab1c", y: "abc", mapped: 2),
        .init(label: "at the end, after a refused digit", offset: 4, x: "ab1c", y: "abc", mapped: 3),
        .init(label: "strictly inside the part that differs", offset: 2, x: "abcd", y: "aXd", mapped: 2),
        .init(label: "x a prefix of y, at the end of x", offset: 2, x: "ab", y: "abc", mapped: 3),
        .init(label: "a refused backspace of the \"c\" of \"abc\"", offset: 2, x: "ab", y: "abc", mapped: 3),
        .init(label: "an empty text settled as \"$\"", offset: 0, x: "", y: "$", mapped: 1),
        .init(label: "\"12\" settled as \"12/\"", offset: 2, x: "12", y: "12/", mapped: 3),
        .init(
            label: "\"ab|d\" settled as \"abcd\": right after a refused backspace from \"abc|d\", one too far after a "
                + "refused forward delete from \"ab|cd\"", offset: 2, x: "abd", y: "abcd", mapped: 3),
        .init(label: "text added in the middle, before the offset", offset: 1, x: "ab", y: "aXb", mapped: 2),
        .init(label: "y a prefix of x, at the end of x", offset: 3, x: "abc", y: "ab", mapped: 2),
        .init(label: "after an emoji that lost its skin tone", offset: 2, x: "a👍🏽b", y: "a👍b", mapped: 2),
        .init(label: "before an emoji that lost its skin tone", offset: 1, x: "a👍🏽b", y: "a👍b", mapped: 1),
        .init(label: "after a family emoji that lost a member", offset: 1, x: "👨‍👩‍👧x", y: "👨‍👩x", mapped: 1),
        .init(label: "after a letter that lost its combining mark", offset: 1, x: "e\u{301}x", y: "ex", mapped: 1),
        .init(
            label: "a refused backspace of \"bo|ok\", before the run the \"o\" was added in", offset: 1, x: "bok",
            y: "book", mapped: 2, refused: true),
        .init(
            label: "\"bok\" accepted as \"book\", before the run", offset: 1, x: "bok", y: "book", mapped: 1,
            refused: false),
        .init(
            label: "\"5.|0\" settled as \"5.00\", before the zeros the model added", offset: 2, x: "5.0", y: "5.00",
            mapped: 2, refused: false),
        .init(label: "\"bok\" settled as \"book\", after the run", offset: 2, x: "bok", y: "book", mapped: 3),
        .init(label: "\"bok\" settled as \"book\", at the start", offset: 0, x: "bok", y: "book", mapped: 0),
        .init(label: "\"bok\" settled as \"book\", at the end", offset: 3, x: "bok", y: "book", mapped: 4),
        .init(label: "a refused \"o\" typed into a run", offset: 3, x: "boook", y: "book", mapped: 3),
    ]

    @Test(arguments: maps)
    func aCaretIsMappedThroughTheCommonPrefixOrSuffix(_ row: Map) {
        for refused in row.refused.map({ [$0] }) ?? [false, true] {
            let mapped = TextDifference.caret(row.offset, from: Array(row.x), to: Array(row.y), refused: refused)
            #expect(mapped == row.mapped, "refused \(refused)")
        }
    }

    // For every x and y as below, and every offset of x: after a refused edit, where y is longer and inserting some
    // text at the offset makes y, a caret there goes after that text; anywhere else, and after any edit not refused,
    // it goes where `map` puts it after added text, as before `insertions`.
    @Test(arguments: [(Array("ab"), 4), (Array("abc"), 3)])
    func aCaretGoesAfterTextThatInsertedAtItMakesTheNewText(_ alphabet: [Character], _ length: Int) {
        let texts = Self.texts(of: alphabet, upTo: length).map(Array.init)
        var failures: [String] = []
        var moved = 0
        for x in texts {
            for y in texts {
                for offset in 0...x.count {
                    let fits = y.count > x.count && y.starts(with: x[..<offset])
                        && y.reversed().starts(with: x[offset...].reversed())
                    let old = Self.suffixFirst(offset, from: x, to: y)
                    let expected = fits ? y.count - (x.count - offset) : old
                    if expected != old { moved += 1 }
                    let refused = TextDifference.caret(offset, from: x, to: y, refused: true)
                    let accepted = TextDifference.caret(offset, from: x, to: y, refused: false)
                    if refused != expected || accepted != old {
                        failures.append("\(String(x))|\(offset) to \(String(y)): \(refused), \(accepted)")
                    }
                }
            }
        }
        #expect(failures.isEmpty, "\(failures.count) cases, first \(failures.prefix(5))")
        #expect(moved > 0)
    }

    // For every x and y of up to four characters from "ab" and up to three from "abc", and every offset of x, `map`
    // gives what testing the common prefix first gave, except, with `afterAddedText`, where the part of x that differs
    // is empty and x and y differ, at that part: there it gives the end of the text y added. Without `afterAddedText`
    // it gives what testing the prefix first gave everywhere.
    @Test(arguments: [(Array("ab"), 4), (Array("abc"), 3)])
    func aTieGoesAfterTheAddedTextOnlyWhenAsked(_ alphabet: [Character], _ length: Int) {
        let texts = Self.texts(of: alphabet, upTo: length).map(Array.init)
        var failures: [String] = []
        var changed = 0
        for x in texts {
            for y in texts {
                let (prefix, suffix) = TextDifference.affixes(x, y)
                let added = x != y && prefix + suffix == x.count
                for offset in 0...x.count {
                    let old = Self.prefixFirst(offset, from: x, to: y)
                    let after = TextDifference.map(offset, from: x, to: y, afterAddedText: true)
                    let before = TextDifference.map(offset, from: x, to: y, afterAddedText: false)
                    let expected = added && offset == prefix ? y.count - suffix : old
                    if added && offset == prefix { changed += 1 }
                    if after != expected || before != old {
                        failures.append("\(String(x))|\(offset) to \(String(y)): \(after), \(before)")
                    }
                }
            }
        }
        #expect(failures.isEmpty, "\(failures.count) cases, first \(failures.prefix(5))")
        #expect(changed > 0)
    }

    /// `map` as it was before a tie went after the added text: the common prefix tested first.
    private static func prefixFirst(_ offset: Int, from x: [Character], to y: [Character]) -> Int {
        let (prefix, suffix) = TextDifference.affixes(x, y)
        if offset <= prefix { return offset }
        if offset >= x.count - suffix { return y.count - (x.count - offset) }
        return y.count - suffix
    }

    /// `map` with the common suffix tested first, so a tie goes after the added text.
    private static func suffixFirst(_ offset: Int, from x: [Character], to y: [Character]) -> Int {
        let (prefix, suffix) = TextDifference.affixes(x, y)
        if offset >= x.count - suffix { return y.count - (x.count - offset) }
        if offset <= prefix { return offset }
        return y.count - suffix
    }

    // For every x and y as above, every selection of x, and an edit refused or not: a caret maps as `caret` places
    // it, and stays a caret; a
    // selection that is not empty starts where the suffix first places its start and ends where the prefix first
    // places its end, and its start never passes its end. So a selection never grows over text the model only added
    // at its end. The letters are ASCII, so UTF-16 offsets are character offsets.
    @Test(arguments: [(Array("ab"), 4), (Array("abc"), 3)])
    func aSelectionStartsAfterAndEndsBeforeTextAddedAtIt(_ alphabet: [Character], _ length: Int) {
        let texts = Self.texts(of: alphabet, upTo: length)
        var failures: [String] = []
        for x in texts {
            for y in texts {
                let from = Array(x), to = Array(y)
                for lower in 0...x.count {
                    for upper in lower...x.count {
                        for refused in [false, true] {
                            let start = lower == upper
                                ? TextDifference.caret(lower, from: from, to: to, refused: refused)
                                : Self.suffixFirst(lower, from: from, to: to)
                            let end = lower == upper ? start : Self.prefixFirst(upper, from: from, to: to)
                            let mapped = TextDifference.map(lower..<upper, from: x, to: y, refused: refused)
                            if start > end || mapped != start..<max(start, end) {
                                let found = "\(mapped), not \(start) \(end)"
                                failures.append("\(x) \(lower)..<\(upper) to \(y), refused \(refused): \(found)")
                            }
                        }
                    }
                }
            }
        }
        #expect(failures.isEmpty, "\(failures.count) cases, first \(failures.prefix(5))")
    }

    struct Rebase: CustomTestStringConvertible, Sendable {
        let label: String
        /// The held text, what the field's edit made of it, and the model's value.
        let base: String
        let typed: String
        let model: String
        /// The text proposed, or nil when the field's text is proposed as it is: the user changed nothing of the held
        /// text, or the change has no place in the model's value.
        let rebased: String?
        var testDescription: String { label }
    }

    static let rebases: [Rebase] = [
        .init(label: "a key after a refused digit", base: "ab1", typed: "ab1c", model: "ab", rebased: "abc"),
        .init(label: "a key after an upper-cased one", base: "a", typed: "ab", model: "A", rebased: "Ab"),
        .init(label: "a third key, upper case", base: "ab", typed: "abc", model: "AB", rebased: "ABc"),
        .init(label: "a backspace inside the part that differs", base: "ab", typed: "a", model: "AB", rebased: nil),
        .init(label: "an insertion inside the part that differs", base: "ab", typed: "axb", model: "AB", rebased: nil),
        .init(label: "a backspace of the refused digit", base: "ab1", typed: "ab", model: "ab", rebased: "ab"),
        .init(label: "a deletion ending at the part that differs", base: "ab1", typed: "a1", model: "ab", rebased: "a"),
        .init(
            label: "a paste over a selection before it", base: "abcd1", typed: "axyd1", model: "abcd", rebased: "axyd"),
        .init(label: "a model that changed by itself", base: "ab1", typed: "ab1c", model: "zab", rebased: "zabc"),
        .init(label: "no change", base: "abc", typed: "abc", model: "ABC", rebased: nil),
        .init(label: "a model equal to the held text", base: "ab", typed: "abc", model: "ab", rebased: "abc"),
        .init(label: "an empty held text", base: "", typed: "a", model: "X", rebased: nil),
        .init(label: "all of the held text deleted", base: "ab1", typed: "", model: "ab", rebased: ""),
        .init(label: "a model that the held text is a prefix of", base: "ab", typed: "abx", model: "abc", rebased: nil),
        .init(
            label: "a key that brings a refused backspace back to the model's value", base: "ab", typed: "abc",
            model: "abc", rebased: nil),
        .init(label: "a clear of a held prefix of the model", base: "ab", typed: "", model: "abc", rebased: nil),
        .init(
            label: "a second backspace during the hold of a refused one", base: "ab", typed: "a", model: "abc",
            rebased: nil),
        .init(
            label: "a key into an empty held text the model prefixed", base: "", typed: "5", model: "$", rebased: nil),
        .init(
            label: "a key away from where the model only added text", base: "1234", typed: "12345", model: "1,234",
            rebased: "1,2345"),
        .init(
            label: "a held text that the model is a prefix of", base: "abc", typed: "abcd", model: "ab", rebased: "abd"),
        .init(label: "a key after an emoji the model refused", base: "a👍🏽", typed: "a👍🏽b", model: "a", rebased: "ab"),
        .init(
            label: "a key after an emoji whose skin tone the model dropped", base: "a👍🏽", typed: "a👍🏽x", model: "a👍",
            rebased: "a👍x"),
        .init(
            label: "a key before an emoji whose skin tone the model dropped", base: "x👍🏽y", typed: "xz👍🏽y",
            model: "x👍y", rebased: "xz👍y"),
        .init(
            label: "a key after a family emoji the model shortened", base: "👨‍👩‍👧", typed: "👨‍👩‍👧!", model: "👨‍👩",
            rebased: "👨‍👩!"),
        .init(
            label: "a key after a refused digit following a combining mark", base: "cafe\u{301}1",
            typed: "cafe\u{301}1!", model: "cafe\u{301}", rebased: "cafe\u{301}!"),
        .init(
            label: "a combining mark that makes a new character of one the model changed", base: "ab",
            typed: "ab\u{301}", model: "aB", rebased: "ab\u{301}"),
        .init(
            label: "a key in a run of equal characters the model added to", base: "bok", typed: "bxok", model: "book",
            rebased: nil),
        .init(
            label: "a second backspace during the hold of a refused one at the end", base: "50", typed: "5",
            model: "50%", rebased: nil),
        .init(label: "a clear of a held text the model added to", base: "50", typed: "", model: "50%", rebased: nil),
    ]

    @Test(arguments: rebases)
    func theUsersChangeIsMadeToTheModelsValue(_ row: Rebase) {
        #expect(TextDifference.rebase(row.typed, from: row.base, onto: row.model) == row.rebased)
    }

    struct Conversion: CustomTestStringConvertible, Sendable {
        let label: String
        let text: String
        /// A UTF-16 offset, and the character offset it is in.
        let utf16: Int
        let characters: Int
        var testDescription: String { label }
    }

    static let toCharacters: [Conversion] = [
        .init(label: "empty text", text: "", utf16: 0, characters: 0),
        .init(label: "past the end of an empty text", text: "", utf16: 2, characters: 0),
        .init(label: "plain letters", text: "abc", utf16: 2, characters: 2),
        .init(label: "end of text", text: "abc", utf16: 3, characters: 3),
        .init(label: "past the end", text: "abc", utf16: 5, characters: 3),
        .init(label: "after an emoji with a skin tone", text: "a👍🏽b", utf16: 5, characters: 2),
        .init(label: "inside an emoji with a skin tone, between its scalars", text: "a👍🏽b", utf16: 3, characters: 1),
        .init(label: "inside the surrogate pair of an emoji", text: "a👍🏽b", utf16: 2, characters: 1),
        .init(label: "after a family emoji joined by zero-width joiners", text: "👨‍👩‍👧x", utf16: 8, characters: 1),
        .init(label: "inside a family emoji", text: "👨‍👩‍👧x", utf16: 5, characters: 0),
        .init(label: "after a letter with a combining mark", text: "e\u{301}x", utf16: 2, characters: 1),
        .init(label: "before the combining mark of a letter", text: "e\u{301}x", utf16: 1, characters: 0),
    ]

    @Test(arguments: toCharacters)
    func aUTF16OffsetIsTheStartOfTheCharacterItIsIn(_ row: Conversion) {
        #expect(TextDifference.characters(utf16: row.utf16, in: row.text) == row.characters)
    }

    static let toUTF16: [Conversion] = [
        .init(label: "empty text", text: "", utf16: 0, characters: 0),
        .init(label: "plain letters", text: "abc", utf16: 2, characters: 2),
        .init(label: "end of text", text: "abc", utf16: 3, characters: 3),
        .init(label: "past the end", text: "abc", utf16: 3, characters: 5),
        .init(label: "after an emoji with a skin tone", text: "a👍🏽b", utf16: 5, characters: 2),
        .init(label: "after a family emoji joined by zero-width joiners", text: "👨‍👩‍👧x", utf16: 8, characters: 1),
        .init(label: "after a letter with a combining mark", text: "e\u{301}x", utf16: 2, characters: 1),
    ]

    @Test(arguments: toUTF16)
    func aCharacterOffsetIsTheUTF16OffsetOfItsStart(_ row: Conversion) {
        #expect(TextDifference.utf16(characters: row.characters, in: row.text) == row.utf16)
    }

    struct Selection: CustomTestStringConvertible, Sendable {
        let label: String
        /// A selection of `x` in UTF-16 offsets, and where it is in `y`.
        let selection: Range<Int>
        let x: String
        let y: String
        let mapped: Range<Int>
        /// Whether the edit was refused, the model settling on the value it held before; nil for both.
        var refused: Bool?
        var testDescription: String { label }
    }

    static let selections: [Selection] = [
        .init(label: "an upper-cased key in the middle", selection: 2..<2, x: "AbC", y: "ABC", mapped: 2..<2),
        .init(label: "a refused key in the middle", selection: 2..<2, x: "a1b", y: "ab", mapped: 1..<1),
        .init(label: "a cut at the end, caret before it", selection: 3..<3, x: "abxcde", y: "abxcd", mapped: 3..<3),
        .init(label: "a cut at the end, caret at the end", selection: 6..<6, x: "abxcde", y: "abxcd", mapped: 5..<5),
        .init(label: "a caret inside the part that changed", selection: 2..<2, x: "XabY", y: "XABY", mapped: 3..<3),
        .init(label: "a selection over a refused key", selection: 1..<4, x: "a1bc", y: "abc", mapped: 1..<3),
        .init(
            label: "a selection over the part that changed", selection: 1..<2, x: "abc", y: "aXYZc",
            mapped: 1..<4),
        .init(
            label: "text the model inserted at the caret comes before it", selection: 2..<2, x: "1234", y: "12-34",
            mapped: 3..<3),
        .init(label: "equal texts", selection: 1..<2, x: "abc", y: "abc", mapped: 1..<2),
        .init(
            label: "a selection that the model added text at the end of does not grow over it", selection: 0..<2,
            x: "ab", y: "abc", mapped: 0..<2),
        .init(
            label: "a selection that starts where the model added text starts after it", selection: 1..<2, x: "ab",
            y: "aXb", mapped: 2..<3),
        .init(
            label: "a caret where the model added text goes after it", selection: 1..<1, x: "ab", y: "aXb",
            mapped: 2..<2),
        .init(label: "all of the text replaced", selection: 3..<3, x: "abc", y: "", mapped: 0..<0),
        .init(
            label: "a refused key after an emoji with a skin tone", selection: 5..<5, x: "👍🏽1x", y: "👍🏽x",
            mapped: 4..<4),
        .init(
            label: "a caret after an emoji with a skin tone, before a refused key", selection: 4..<4, x: "👍🏽x1",
            y: "👍🏽x", mapped: 4..<4),
        .init(
            label: "a caret after a family emoji that the model kept", selection: 8..<8, x: "👨‍👩‍👧ab", y: "👨‍👩‍👧AB",
            mapped: 8..<8),
        .init(
            label: "a caret inside an emoji goes to its start", selection: 3..<3, x: "a👍🏽b", y: "a👍🏽B",
            mapped: 1..<1),
        .init(
            label: "a caret after a letter with a combining mark", selection: 2..<2, x: "e\u{301}1", y: "e\u{301}",
            mapped: 2..<2),
        .init(
            label: "a refused backspace of \"bo|ok\" puts the caret back between the two \"o\"s", selection: 1..<1,
            x: "bok", y: "book", mapped: 2..<2, refused: true),
        .init(
            label: "\"bok\" accepted as \"book\" leaves the caret before the run", selection: 1..<1, x: "bok",
            y: "book", mapped: 1..<1, refused: false),
        .init(
            label: "the \"o\" of \"bok\" selected, settled as \"book\", stays one character", selection: 1..<2,
            x: "bok", y: "book", mapped: 1..<2),
        .init(label: "a refused \"o\" typed into a run", selection: 3..<3, x: "boook", y: "book", mapped: 3..<3),
    ]

    @Test(arguments: selections)
    func eachEndOfASelectionIsMappedInUTF16Offsets(_ row: Selection) {
        for refused in row.refused.map({ [$0] }) ?? [false, true] {
            #expect(
                TextDifference.map(row.selection, from: row.x, to: row.y, refused: refused) == row.mapped,
                "refused \(refused)")
        }
    }

    /// Every text of up to `length` characters from `alphabet`.
    private static func texts(of alphabet: [Character], upTo length: Int) -> [String] {
        var all = [""]
        var last = [""]
        for _ in 0..<length {
            last = last.flatMap { text in alphabet.map { text + String($0) } }
            all += last
        }
        return all
    }

    // What `SettledText.edit` proposes for a set of T while B is held over the model's M, for every B and M of up to
    // four characters from "ab" and up to three from "abc", with T each of M and the empty text: a text equal to the
    // model's value proposes the model's value, and an empty text proposes the empty text, so a key that undoes a
    // refusal and a clear are never made into something else.
    @Test(arguments: [(Array("ab"), 4), (Array("abc"), 3)])
    func aTextEqualToTheModelsValueOrEmptyIsProposedAsItIs(_ alphabet: [Character], _ length: Int) {
        let texts = Self.texts(of: alphabet, upTo: length)
        var failures: [String] = []
        for base in texts {
            for model in texts {
                for typed in [model, ""] {
                    let rebased = model != base ? TextDifference.rebase(typed, from: base, onto: model) : nil
                    let proposed = rebased ?? typed
                    if proposed != typed {
                        failures.append("B \"\(base)\" M \"\(model)\" T \"\(typed)\" proposes \"\(proposed)\"")
                    }
                }
            }
        }
        #expect(failures.isEmpty, "\(failures.count) cases, first \(failures.prefix(5))")
    }
}
