/// How one text differs from another, as one contiguous replacement: what `OahuSettled` uses to apply a change the user
/// made to a held text to the model's value instead, and to keep the caret's place in the text when the field shows a
/// settled value. Texts are compared by `Character`, so a replacement never splits a grapheme: an emoji with a modifier
/// or a joiner, or a letter with a combining mark, is one unit. Offsets count characters, except where a function says
/// it takes UTF-16 offsets, as UIKit's selection does.
enum TextDifference {
    /// The length of the longest common prefix of `x` and `y`, and of the longest common suffix that does not overlap
    /// it in either text. `x[prefix ..< x.count - suffix]` is then replaced by `y[prefix ..< y.count - suffix]`, and
    /// both are empty when the texts are equal.
    static func affixes(
        _ x: [Character], _ y: [Character], equal: (Character, Character) -> Bool = (==)
    ) -> (prefix: Int, suffix: Int) {
        var prefix = 0
        while prefix < x.count, prefix < y.count, equal(x[prefix], y[prefix]) { prefix += 1 }
        var suffix = 0
        while suffix < x.count - prefix, suffix < y.count - prefix, equal(x[x.count - 1 - suffix], y[y.count - 1 - suffix]) {
            suffix += 1
        }
        return (prefix, suffix)
    }

    /// Where `y` only adds text to `x`, the offsets of `x` it may have been added at: more than one where the text
    /// added is in a run of equal characters, as "bok" and "book" at 1 and 2. `affixes` puts the change at the last.
    /// Nil when `y` does not only add text to `x`.
    static func insertions(_ x: [Character], _ y: [Character]) -> ClosedRange<Int>? {
        let (prefix, suffix) = affixes(x, y)
        guard y.count > x.count, prefix + suffix == x.count else { return nil }
        var fullSuffix = suffix
        while fullSuffix < x.count, x[x.count - 1 - fullSuffix] == y[y.count - 1 - fullSuffix] { fullSuffix += 1 }
        return (x.count - fullSuffix)...prefix
    }

    /// Where offset `offset` of `x` is in `y`: an offset in the common suffix keeps its distance from the end, one in
    /// the common prefix is the same, and one strictly inside the part of `x` that differs goes to the end of the part
    /// of `y` that replaces it. The two affixes meet only where the part of `x` that differs is empty, as when `y` only
    /// added text to `x`, and there `afterAddedText` says which wins: the suffix, which puts the offset after the added
    /// text, or the prefix, which leaves it before. A caret and the start of a selection go after it (see the
    /// selection's `map`); the end of a selection stays before it.
    static func map(_ offset: Int, from x: [Character], to y: [Character], afterAddedText: Bool) -> Int {
        let (prefix, suffix) = affixes(x, y)
        let inSuffix = offset >= x.count - suffix, inPrefix = offset <= prefix
        if inSuffix && (afterAddedText || !inPrefix) { return y.count - (x.count - offset) }
        if inPrefix { return offset }
        return y.count - suffix
    }

    /// Where a caret at offset `offset` of `x` is in `y`: as `map` puts it after added text, except that after a
    /// `refused` edit, where `y` only added text to `x`, it goes after it at any of the `insertions`, as inserting the
    /// text there makes `y`. Only a refusal says the text was there before the edit: "5|0" typed as "5.|0" and settled
    /// as "5.00" gives texts that also allow 3, but the caret belongs at 2, before the zeros the model added.
    static func caret(_ offset: Int, from x: [Character], to y: [Character], refused: Bool) -> Int {
        if refused, let added = insertions(x, y), added.contains(offset) { return y.count - (x.count - offset) }
        return map(offset, from: x, to: y, afterAddedText: true)
    }

    /// Where the selection `selection` of `x` is in `y`, in UTF-16 offsets, as UIKit counts them: each end is turned
    /// into characters, mapped by `map`, and turned back, and an end that would come before the start is put at it.
    /// Where the model only added text exactly at an end, the start of a selection goes after the added text, and its
    /// end stays before it, so a selection never grows over text the user did not select: "ab" all selected, settled as
    /// "abc", stays "ab" selected, and the next key does not replace the "c". A caret is mapped once and stays a caret,
    /// placed by `caret`: after a `refused` edit it goes after the added text wherever in `insertions` it is. So a
    /// refused backspace, "abc" with the caret at 3 giving "ab", settled as "abc", puts the caret back at 3, and
    /// "bo|ok" giving "b|ok", settled as "book", back at 2; "" settled as "$" puts it after the "$"; "12" settled as
    /// "12/" after the "/"; and at the end of a text it goes to the end, as UIKit puts it. The ends of a selection keep
    /// to the one offset `affixes` gives, as the range would collapse "bok" with the "o" selected, settled as "book".
    /// Two cases are wrong, and the texts cannot tell them: a refused forward delete, "ab|cd" giving "ab|d", settled as
    /// "abcd", puts the caret at 3 where it was at 2, as a refused backspace from "abc|d" gives the same two texts and
    /// the same caret, and there 3 is right; so does one in a run of equal characters, "b|ook" giving "b|ok", settled
    /// as "book", which puts it at 2 where it was at 1. Only the selection before the edit could tell the two apart,
    /// and the view first learns of an edit after it; the backspace is preferred, as it is the key the software
    /// keyboard has. And a model that settles "12" as "12/" makes a backspace after the "/" seem to do nothing, as "12"
    /// settled as "12/" looks the same as a refused backspace; so it does without the view too, where the caret goes to
    /// the end.
    static func map(_ selection: Range<Int>, from x: String, to y: String, refused: Bool) -> Range<Int> {
        let from = Array(x), to = Array(y)
        let lower = characters(utf16: selection.lowerBound, in: x)
        let upper = characters(utf16: selection.upperBound, in: x)
        let start = lower == upper
            ? caret(lower, from: from, to: to, refused: refused) : map(lower, from: from, to: to, afterAddedText: true)
        let end = lower == upper ? start : max(start, map(upper, from: from, to: to, afterAddedText: false))
        return utf16(characters: start, in: y)..<utf16(characters: end, in: y)
    }

    /// The offset in characters of UTF-16 offset `offset` of `text`. An offset inside a character, between the
    /// scalars of an emoji or before a combining mark, goes to that character's start; one past the end, to the end.
    static func characters(utf16 offset: Int, in text: String) -> Int {
        var units = 0
        var count = 0
        for character in text {
            units += character.utf16.count
            if units > offset { break }
            count += 1
        }
        return count
    }

    /// The UTF-16 offset of character offset `offset` of `text`; one past the end is the end.
    static func utf16(characters offset: Int, in text: String) -> Int {
        text.prefix(max(0, offset)).utf16.count
    }

    /// The user's change of `base` into `typed`, made to `model` instead: the change is the one replacement that
    /// `affixes` finds between `base` and `typed`, and each of its ends is mapped from `base` into `model`. Nil when
    /// `typed` is to be proposed as it is:
    /// - `typed` equals `base`: the user changed nothing of the held text, so there is no change to make;
    /// - an end of the change has no place in `model`: it lies strictly inside the part where `base` and `model`
    ///   differ, where no offset of `model` corresponds to it; or the model only added text to `base`, and the end is
    ///   at one of the `insertions`, where it cannot be told whether the change goes before or after the text the
    ///   model added.
    /// So a key typed at the end of "ab" held over the model's "abc" proposes the field's text "abc", not "abcc"; a
    /// clear of it proposes "", not "c"; "5" typed into an empty held text over the model's "$" proposes "5", not
    /// "5$"; and "x" typed after the "b" of "bok" held over "book" proposes "bxok", not "bxook". A second backspace,
    /// "50" held over "50%" giving "5", proposes "5", not "5%": typed after the hold, the caret is back after the "%"
    /// and that backspace is refused too, so the result is the same fast and slow. A change elsewhere is still made
    /// to `model`: "5" at the end of "1234" held over "1,234" proposes "1,2345". An end where the model only added
    /// text never reaches `map`, so which side wins a tie there, `afterAddedText`, does not change what is proposed.
    static func rebase(_ typed: String, from base: String, onto model: String) -> String? {
        if typed.utf8.elementsEqual(base.utf8) { return nil }
        let base = Array(base), typed = Array(typed), model = Array(model)
        // A spelling change is part of the edit. Positions in the model and caret mapping still use graphemes.
        let (prefix, suffix) = affixes(base, typed) { $0.utf8.elementsEqual($1.utf8) }
        let (same, sameEnd) = affixes(base, model)
        let differs = same..<(base.count - sameEnd)
        let ends = [prefix, base.count - suffix]
        let added = insertions(base, model)
        let noPlace = { (end: Int) in
            (end > differs.lowerBound && end < differs.upperBound) || added?.contains(end) == true
        }
        if ends.contains(where: noPlace) { return nil }
        let start = map(ends[0], from: base, to: model, afterAddedText: true)
        let end = max(start, map(ends[1], from: base, to: model, afterAddedText: true))
        return String(model[..<start]) + String(typed[prefix..<(typed.count - suffix)]) + String(model[end...])
    }
}
