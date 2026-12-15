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
        var testDescription: String { label }
    }

    static let maps: [Map] = [
        .init(label: "equal texts, start", offset: 0, x: "abc", y: "abc", mapped: 0),
        .init(label: "equal texts, end", offset: 3, x: "abc", y: "abc", mapped: 3),
        .init(label: "empty x", offset: 0, x: "", y: "ab", mapped: 0),
        .init(label: "in the prefix", offset: 1, x: "ab1", y: "ab", mapped: 1),
        .init(label: "at the end of the prefix", offset: 2, x: "ab1", y: "ab", mapped: 2),
        .init(label: "at the start of the suffix", offset: 3, x: "ab1c", y: "abc", mapped: 2),
        .init(label: "at the end, after a refused digit", offset: 4, x: "ab1c", y: "abc", mapped: 3),
        .init(label: "strictly inside the part that differs", offset: 2, x: "abcd", y: "aXd", mapped: 2),
        .init(label: "x a prefix of y, at the end of x", offset: 2, x: "ab", y: "abc", mapped: 2),
        .init(label: "y a prefix of x, at the end of x", offset: 3, x: "abc", y: "ab", mapped: 2),
        .init(label: "after an emoji that lost its skin tone", offset: 2, x: "a👍🏽b", y: "a👍b", mapped: 2),
        .init(label: "before an emoji that lost its skin tone", offset: 1, x: "a👍🏽b", y: "a👍b", mapped: 1),
        .init(label: "after a family emoji that lost a member", offset: 1, x: "👨‍👩‍👧x", y: "👨‍👩x", mapped: 1),
        .init(label: "after a letter that lost its combining mark", offset: 1, x: "e\u{301}x", y: "ex", mapped: 1),
    ]

    @Test(arguments: maps)
    func anOffsetIsMappedThroughTheCommonPrefixOrSuffix(_ row: Map) {
        #expect(TextDifference.map(row.offset, from: Array(row.x), to: Array(row.y)) == row.mapped)
    }

    struct Rebase: CustomTestStringConvertible, Sendable {
        let label: String
        /// The held text, what the field's edit made of it, and the model's value.
        let base: String
        let typed: String
        let model: String
        /// The text proposed, or nil when the change has no place in the model's value.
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
        .init(label: "no change", base: "abc", typed: "abc", model: "ABC", rebased: "ABC"),
        .init(label: "a model equal to the held text", base: "ab", typed: "abc", model: "ab", rebased: "abc"),
        .init(label: "an empty held text", base: "", typed: "a", model: "X", rebased: "aX"),
        .init(label: "all of the held text deleted", base: "ab1", typed: "", model: "ab", rebased: ""),
        .init(
            label: "a model that the held text is a prefix of", base: "ab", typed: "abx", model: "abc", rebased: "abxc"),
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
    ]

    @Test(arguments: rebases)
    func theUsersChangeIsMadeToTheModelsValue(_ row: Rebase) {
        #expect(TextDifference.rebase(row.typed, from: row.base, onto: row.model) == row.rebased)
    }
}
