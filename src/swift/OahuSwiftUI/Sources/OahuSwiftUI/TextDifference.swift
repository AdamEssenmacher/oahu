/// How one text differs from another, as one contiguous replacement: what `OahuSettled` uses to apply a change the user
/// made to a held text to the model's value instead. Texts are compared by `Character`, so a replacement never splits
/// a grapheme: an emoji with a modifier or a joiner, or a letter with a combining mark, is one unit. Offsets count
/// characters.
enum TextDifference {
    /// The length of the longest common prefix of `x` and `y`, and of the longest common suffix that does not overlap
    /// it in either text. `x[prefix ..< x.count - suffix]` is then replaced by `y[prefix ..< y.count - suffix]`, and
    /// both are empty when the texts are equal.
    static func affixes(_ x: [Character], _ y: [Character]) -> (prefix: Int, suffix: Int) {
        var prefix = 0
        while prefix < x.count, prefix < y.count, x[prefix] == y[prefix] { prefix += 1 }
        var suffix = 0
        while suffix < x.count - prefix, suffix < y.count - prefix, x[x.count - 1 - suffix] == y[y.count - 1 - suffix] {
            suffix += 1
        }
        return (prefix, suffix)
    }

    /// Where offset `offset` of `x` is in `y`: an offset in the common prefix is the same, one in the common suffix
    /// keeps its distance from the end, and one strictly inside the part of `x` that differs goes to the end of the
    /// part of `y` that replaces it.
    static func map(_ offset: Int, from x: [Character], to y: [Character]) -> Int {
        let (prefix, suffix) = affixes(x, y)
        if offset <= prefix { return offset }
        if offset >= x.count - suffix { return y.count - (x.count - offset) }
        return y.count - suffix
    }

    /// The user's change of `base` into `typed`, made to `model` instead: the change is the one replacement that
    /// `affixes` finds between `base` and `typed`, and each of its ends is mapped from `base` into `model`. Nil when
    /// `typed` is to be proposed as it is:
    /// - `typed` equals `base`: the user changed nothing of the held text, so there is no change to make;
    /// - an end of the change has no place in `model`: it lies strictly inside the part where `base` and `model`
    ///   differ, where no offset of `model` corresponds to it; or that part of `base` is empty, as when the model only
    ///   added text to `base`, and the end is at it, where it cannot be told whether the change goes before or after
    ///   the text the model added.
    /// So a key typed at the end of "ab" held over the model's "abc" proposes the field's text "abc", not "abcc"; a
    /// clear of it proposes "", not "c"; and "5" typed into an empty held text over the model's "$" proposes "5", not
    /// "5$". A change elsewhere is still made to `model`: "5" at the end of "1234" held over "1,234" proposes "1,2345".
    static func rebase(_ typed: String, from base: String, onto model: String) -> String? {
        if typed == base { return nil }
        let base = Array(base), typed = Array(typed), model = Array(model)
        let (prefix, suffix) = affixes(base, typed)
        let (same, sameEnd) = affixes(base, model)
        let differs = same..<(base.count - sameEnd)
        let ends = [prefix, base.count - suffix]
        let noPlace = { (end: Int) in
            (end > differs.lowerBound && end < differs.upperBound)
                || (differs.isEmpty && base != model && end == differs.lowerBound)
        }
        if ends.contains(where: noPlace) { return nil }
        let start = map(ends[0], from: base, to: model)
        let end = max(start, map(ends[1], from: base, to: model))
        return String(model[..<start]) + String(typed[prefix..<(typed.count - suffix)]) + String(model[end...])
    }
}
