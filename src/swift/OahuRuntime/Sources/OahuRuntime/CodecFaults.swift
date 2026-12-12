// The process stops for a fault in a codec. An `@inlinable` method is compiled into the codec's module with that
// module's checks, so under `-Ounchecked` a `precondition` in it would be dropped and a `preconditionFailure` would be
// taken as unreachable. Such a method compares inline, a real branch in any build, and on failure calls one of these,
// which stay in the runtime and stop as the runtime's build decides.

@usableFromInline @inline(never)
func stopOnNoValues() -> Never {
    preconditionFailure("An enum or union has at least one value or case.")
}

@usableFromInline @inline(never)
func stopOnIndexOutOfRange() -> Never {
    preconditionFailure("An index must be below the number of values or cases.")
}

@usableFromInline @inline(never)
func stopOnItemReadNothing() -> Never {
    preconditionFailure("A list item must consume at least one byte.")
}

@usableFromInline @inline(never)
func stopOnItemWroteNothing() -> Never {
    preconditionFailure("A list item must occupy at least one byte.")
}
