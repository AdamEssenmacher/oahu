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
    /// `affixes` finds between `base` and `typed`, and each of its ends is mapped from `base` into `model`. Nil when an
    /// end lies strictly inside the part where `base` and `model` differ, where no offset of `model` corresponds to it.
    static func rebase(_ typed: String, from base: String, onto model: String) -> String? {
        let base = Array(base), typed = Array(typed), model = Array(model)
        let (prefix, suffix) = affixes(base, typed)
        let (same, sameEnd) = affixes(base, model)
        let ends = [prefix, base.count - suffix]
        if ends.contains(where: { $0 > same && $0 < base.count - sameEnd }) { return nil }
        let start = map(ends[0], from: base, to: model)
        let end = max(start, map(ends[1], from: base, to: model))
        return String(model[..<start]) + String(typed[prefix..<(typed.count - suffix)]) + String(model[end...])
    }
}
