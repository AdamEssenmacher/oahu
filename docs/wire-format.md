# Wire format

Oahu's C# and native code exchange values as bytes in the format this page specifies. Every implementation of the format must read and write exactly these bytes. In C#, `OahuWriter` writes the format and `OahuReader` reads it, both in the `AdamE.Oahu.Wire` namespace.

This page covers the whole format: messages, variable-length integers, counts, booleans, signed integers, doubles, strings, instants and durations, days and times of day, colors, bytes, nullable values, lists, records, the no-value type, enums, unions, the batches of a keyed list and the nesting depth of records and unions.

The Swift [`OahuRuntime` package](../src/swift/OahuRuntime) implements the whole format. It reads and writes variable-length integers, counts, booleans, signed integers, doubles, strings, instants, durations, days, times of day, colors, bytes, nullable values, lists, the indexes of enums and unions, and keyed-list batches. A record's codec writes or reads its fields in order inside `nested`, which counts the nesting depth. A union's codec does the same with its case's index and that case's fields. The no-value type is no bytes, so a codec writes and reads nothing for it, and the runtime has no method for it, as in C#.

Swift's `OahuReader` owns a snapshot of the message. Passing a `[UInt8]` shares the array’s copy-on-write storage. Passing an `UnsafeRawBufferPointer` copies its bytes during initialization, so decoding can continue after the buffer’s lifetime ends. Read the fields in order and call `ensureEnd()` before applying the value. A failed read throws `OahuFormatError` with the cause and the zero-based offset of the value or first leftover byte. The reader stays at that offset. `readNullable`, `readList` and `readBatch` take a closure that reads one value, item or row from the `inout` reader. After a malformed item or operation, the ones before it have been read. A codec can instead read a list in a loop of its own, which saves a closure's frames for each list around a value of a recursive type: `readListCount()` reads the count and checks it as `readList` does, and returns a `ListCursor` that holds it as `count`; `while reader.nextItem(&list) { ... }` then reads one item each time round. A cursor cannot be copied, so each list has one. `nextItem(_:)` checks that the item before consumed at least one byte, including after the last item, when it returns false. Run the loop until it does: a loop that stops early leaves the rest of the list to be read as what follows, which can read as a valid message, so the reader counts the lists from `readListCount()` whose end `nextItem` has not yet reported, and `ensureEnd()` rejects a message that leaves any, with reason `.unfinishedList` at the reader's offset, before it checks for leftover bytes. Each cursor also records its scope when it is opened: the lists open outside it and the reader's nesting depth. A list goes on only while its scope is the innermost: not while a list opened after it is open, and not inside a list item of `readList`, a batch row of `readBatch`, a nullable value of `readNullable` or a record or union value begun after it. A cursor used anywhere else ends its list there, and `ensureEnd()` rejects the message with `.unfinishedList`, even if the inner list is ended later. Each such item, row and nullable value is an open list of its own while its closure runs, and must leave the reader's lists as it found them, or the message is rejected the same way; this holds when its closure throws too, so a codec that catches the error goes on at the level it had, unless the closure left a list open or misused one. A record or union value must leave the lists as it found them too, by a return or a throw, so a cursor opened inside a value cannot be used after it; a thrown error still leaves first. With every scope leaving the lists it found, a cursor's scope, the lists open outside it plus the depth, names only that cursor among the lists still open. A malformed value thrown out of the loop is reported instead, since `ensureEnd()` is not reached. A codec that does not call `ensureEnd()` gets no check, so call it for every message. Like `.insufficientStack`, `.unfinishedList` is a fault in a Swift codec, not a rule of the format, and no test vector names it. A nullable value needs no closure either: read its presence byte with `readPresence()` and the payload with its own codec. A list item or batch row that reads no bytes, and `readIndex(count:)` with a count below 1, are faults in a codec, not in the input: they stop the process, unless the codec has already misused a list, which is reported by `ensureEnd()` instead. A codec that a connection runs to decode a message reports the fault through the connection first, as the connection reports its own faults: once, to its port, on the thread where it was detected, as `Stream 4 failed during delivery: A list item must consume at least one byte.`, and then the connection stops. Only the codec the connection runs for the stream or member is reported so: code the connection calls out to, such as the port, an apply or a preview port's own readers and writers, runs outside it, even when a codec called it. A codec run on its own, with no connection, stops with the rule alone as its message. Either way the stop [writes its message to standard error and the unified log and calls `abort()`](architecture.md#how-a-swift-stop-ends-the-process), in an optimized build too, and it does not return, even after a test's stop that returns. The reader cannot be copied, so a codec cannot save one and restore it to go back: its offset, nesting depth and open lists are its own and always belong together, with no allocation besides the message. When a record or union value ends, `nested` checks that the reader in place is at the depth the value set; a codec that left the value on another reader is rejected there with `.unfinishedList`, and so is that reader's message. A reader dropped inside a value, as when a codec puts a new reader in place of its own inside one, is a fault in a codec too: only the reader's deinit sees it, so it is reported through the connection whose codec run drops it, as `Stream 4 failed during delivery: A reader was dropped inside a record or union value.`, and stops the process, or stops with the rule alone where no connection's codec is running. An error thrown inside values sets the depth back as it passes each one, so a reader it leaves is never dropped inside one. A codec that puts a different reader in place of its own is outside what these checks cover, the depth limit included.

Swift's `OahuWriter` appends fields to its own buffer. A Swift `Int` can hold counts outside the wire range, so `writeCount(_:)` throws `OahuWriteError` for a negative count or one above `Int32.max`. `writeBatch` checks each operation, including its row's key, before writing any of its bytes. A Swift string cannot hold a lone surrogate, so the key check refuses only U+0000. `writeBatch` takes the collection's `count` as the batch's count and checks the iteration against it, as `writeList` does: a `count` of zero is refused as `.emptyBatch` before any byte, and operations that iterate more or fewer than a `count` above zero are refused with `.listCountMismatch` where it is called. `writeListCount(_:)` writes a collection's count, refusing it as `writeList` does, and returns a `ListCursor`; `while let item = writer.nextItem(&list) { ... }` then writes one item each time round, with the same check that the item before wrote at least one byte. As on the reader, a cursor cannot be copied, and a list goes on only while it is the innermost open list: an outer list's cursor used while an inner list was left early ends its list there and refuses the message with `.unfinishedList`. The cursor's scope is checked as on the reader, and each item of `writeList`, row of `writeBatch` and nullable value of `writeNullable` is an open list of its own while its closure runs, which must leave the writer's lists as it found them, or the message is refused with `.unfinishedList`; so must a record or union value that returns, and one that throws has its error recorded first. The count is written before the items, so the cursor counts the items it hands out: a collection that iterates more or fewer items than its `count` is refused with `OahuWriteError.listCountMismatch`, and its list ends there. `writeList` counts the items the same way and throws `.listCountMismatch` where it is called. It uses no cursor, as `readList` uses none: the closure form cannot leave a list early, and an error thrown out of its closure is the message's refusal. The writer's own methods record what they refuse, so `encode` refuses the message even when the loop catches the error. A writing loop must run until `nextItem` returns nil, which is also when the last item is checked. The writer counts the lists from `writeListCount` whose end `nextItem` has not yet reported, in nested lists and records too, and `encode` refuses a message that leaves any with `OahuWriteError.unfinishedList`, so a loop that stops early never sends fewer items than its count. When a refusal made the loop stop, `encode` throws that refusal instead. A list item or batch row that writes no bytes, and `writeIndex(_:count:)` with an index outside the type's values or cases, stop the process as on the reader; a codec that a connection runs to write a member's argument reports the fault through the connection first, as `Member 7 failed while writing its argument: An index must be below the number of values or cases.` An item or row that writes no bytes because its codec caught a refusal ends with that message's first refusal instead: `writeList` and `writeBatch` throw it, and `nextItem` ends the list there, so `encode` throws it.

`OahuWriter.encode` runs a codec on a new writer and returns the message's bytes; it is the only way to make a writer and to get them. A refused write, even one the codec caught, refuses the whole message: `encode` throws the first refusal instead of returning bytes, and without one, `.unfinishedList` if a list was left open. The writer cannot be copied, so a codec cannot save one and restore it: its bytes, first refusal, nesting depth, open lists and the stack check's thread are its own and always belong together. When a record or union value ends, `nested` checks that the writer in place is at the depth the value set, and refuses the message of a writer that a codec left there with `.unfinishedList`. A writer dropped inside a value, which only a codec that swapped writers between `encode` calls can cause, is reported and stops the process as a reader dropped inside one does. A refusal thrown inside values sets the depth back as it passes each one, so a writer it leaves is never dropped inside one. A codec that puts a different reader or writer in place of its own is outside what these checks cover. Swift's exclusive access to the `inout` reader or writer keeps a collection or key accessor from writing during a batch, and a closure cannot return early from its caller, so neither needs a check at run time.

## Messages

A message is the bytes of one value and nothing else. It has no header, tag, length or schema. Both sides are generated from the same contract, so the reader already knows the type of the value it reads.

A contract is a C# interface marked `[OahuContract]` that declares what a screen observes and calls, and with it the types of the values that cross; [Contracts](contracts.md) describes it. A codec is the code, generated from the contract, that writes and reads the values of one type: in C# it calls `OahuWriter` and `OahuReader`, and each native language has its own.

A reader reads the value from the first byte. When the value is read, the message must have ended. Bytes left over make the message malformed. A message can be empty, when its value is no bytes, as the value of the [no-value type](#the-no-value-type) is.

## Variable-length integers

An unsigned 64-bit integer is written as unsigned LEB128:

- The value is split into groups of 7 bits, starting with the lowest.
- Each group is written as one byte, lowest group first. The group is in the byte's low 7 bits.
- The byte's high bit (`0x80`) is set on every byte except the last.

A writer always writes the shortest form: it stops after the highest group that is not zero. Zero is one byte, `00`. An integer takes 1 to 10 bytes.

| Value | Bytes |
| --- | --- |
| 0 | `00` |
| 127 | `7f` |
| 128 | `80 01` |
| 300 | `ac 02` |
| 16,383 | `ff 7f` |
| 16,384 | `80 80 01` |
| 4,294,967,295 | `ff ff ff ff 0f` |
| 18,446,744,073,709,551,615 (the largest) | `ff ff ff ff ff ff ff ff ff 01` |

A reader accepts a longer form than the shortest, up to 10 bytes. For example, `80 00` and `80 80 80 80 80 80 80 80 80 00` are both read as 0. In a 10-byte integer the last byte holds only the value's top bit, so it must be `00` or `01`. A tenth byte with its high bit set makes the integer longer than 10 bytes, whatever follows, including the end of the input: a reader rejects `80 80 80 80 80 80 80 80 80 80` as too long, not as cut short, and does not read an eleventh byte.

## Counts

A count, such as a length or a number of items, is a whole number from 0 to 2,147,483,647, the largest value of a C# `int`. It is written as a variable-length integer. A writer refuses a negative count.

A reader rejects a count larger than 2,147,483,647, even when the integer itself is well formed.

A reader checks that a count is a valid count first, and only then compares it with the bytes that remain. So a length or count above 2,147,483,647 is rejected as a count that is too large, whatever follows.

## Booleans

A boolean is one byte: `00` for false, `01` for true.

A reader rejects any other byte, such as `02` or `ff`.

## Signed integers

An `int` (32 bits) and a `long` (64 bits) are signed. Each is first zigzag-encoded into an unsigned value, which is then written as a variable-length integer.

Zigzag encoding maps values near zero, negative or positive, to small unsigned values, so they take few bytes. Zero maps to 0, then the values alternate: -1, 1, -2, 2 and so on. A value `n` that is zero or more maps to `2n`; a negative value maps to `-2n - 1`. In bit operations, encode a 64-bit `n` as `(n << 1) ^ (n >> 63)`, where `>>` is an arithmetic right shift (use 31 for a 32-bit value). Decode `z` as `(z >>> 1) ^ -(z & 1)`, where `>>>` is a logical right shift.

| Value | Zigzag value | Bytes |
| --- | --- | --- |
| 0 | 0 | `00` |
| -1 | 1 | `01` |
| 1 | 2 | `02` |
| -2 | 3 | `03` |
| 2 | 4 | `04` |
| 63 | 126 | `7e` |
| -64 | 127 | `7f` |
| 64 | 128 | `80 01` |
| -65 | 129 | `81 01` |
| 2,147,483,647 (the largest `int`) | 4,294,967,294 | `fe ff ff ff 0f` |
| -2,147,483,648 (the smallest `int`) | 4,294,967,295 | `ff ff ff ff 0f` |
| 9,223,372,036,854,775,807 (the largest `long`) | 18,446,744,073,709,551,614 | `fe ff ff ff ff ff ff ff ff 01` |
| -9,223,372,036,854,775,808 (the smallest `long`) | 18,446,744,073,709,551,615 | `ff ff ff ff ff ff ff ff ff 01` |

An `int` and a `long` with the same value have the same bytes. An `int` takes 1 to 5 bytes and a `long` 1 to 10.

A reader of an `int` reads the variable-length integer, then checks its value: the zigzag value must be at most 4,294,967,295. A larger value does not fit in 32 bits, and the reader rejects it. Only the value counts, not the number of bytes. So a longer form than the shortest is accepted when its value fits: `ff ff ff ff 8f 00` is read as -2,147,483,648. `80 80 80 80 10`, whose value is 4,294,967,296, is rejected, as is any longer form of a value that large.

In Swift, `readInt()` returns an `Int32` and `readLong()` returns an `Int64`. Write those values with `writeInt(_:)` and `writeLong(_:)`. For a Swift `Int` from a model or control, use `try writer.writeInt(exactly: value)`. It throws `OahuWriteError.intOverflow` before writing if the value is outside the signed 32-bit range.

## Doubles

A double is eight bytes: its IEEE 754 binary64 bit pattern, lowest byte first. The byte order is the same on every machine.

| Value | Bytes |
| --- | --- |
| 0 | `00 00 00 00 00 00 00 00` |
| -0 | `00 00 00 00 00 00 00 80` |
| 1.5 | `00 00 00 00 00 00 f8 3f` |
| -2.5 | `00 00 00 00 00 00 04 c0` |
| The largest finite double | `ff ff ff ff ff ff ef 7f` |
| The smallest positive double | `01 00 00 00 00 00 00 00` |
| Positive infinity | `00 00 00 00 00 00 f0 7f` |
| Negative infinity | `00 00 00 00 00 00 f0 ff` |
| A quiet NaN | `00 00 00 00 00 00 f8 7f` |

Every bit pattern is a valid double. A writer writes the bits of the value it is given, and a reader produces the value with the bits it read; neither changes a bit. 0 and -0, and positive and negative infinity, are ordinary values, and their bytes are exact. A reader rejects a double only when fewer than eight bytes remain.

A NaN is written and read with its bits unchanged too. But a language runtime may quieten a signalling NaN before the writer ever sees it. So the format does not promise that a NaN's payload survives from one side of an app to the other, and nothing should depend on it.

## Strings

A string is its length as a count, then that many bytes of UTF-8. The length is the number of UTF-8 bytes, not the number of characters. There is no terminator and no byte-order mark.

A reader reads the length as a count first, and only then compares it with the bytes that remain, as [Counts](#counts) says. So a length above 2,147,483,647 is rejected as a count that is too large, whatever follows.

| Value | Bytes |
| --- | --- |
| The empty string | `00` |
| `Milk` | `04 4d 69 6c 6b` |
| `é` (U+00E9) | `02 c3 a9` |
| `€` (U+20AC) | `03 e2 82 ac` |
| `😀` (U+1F600) | `04 f0 9f 98 80` |
| U+10FFFF, the highest code point | `04 f4 8f bf bf` |
| `a`, U+0000, `b` | `03 61 00 62` |
| U+FEFF | `03 ef bb bf` |
| 128 `a` characters | `80 01`, then 128 bytes of `61` |
| 64 `é` characters | `80 01`, then 64 pairs of `c3 a9` |

U+0000 and U+FEFF are ordinary characters. The one exception, a runtime whose strings cannot hold U+0000, is given with the reader's rule below. A reader keeps a U+FEFF at the start of a string; it is not taken as a byte-order mark.

The bytes of a string are always well-formed UTF-8 as the Unicode standard defines it.

A writer writes every string, even one that is not well-formed UTF-16. It writes each lone surrogate as U+FFFD, the bytes `ef bf bd`. A lone surrogate is a high surrogate that no low surrogate follows, or a low surrogate that no high surrogate comes before; a low surrogate followed by a high one is two lone surrogates, written as two U+FFFD. The length counts the three bytes of each U+FFFD. The reason: a string cut in the middle of a character should show one replacement character on the screen, not end the app. The string the reader produces then differs from the writer's string in that character: it has U+FFFD where the writer's string had the lone surrogate. That is why a keyed-list row key holds no lone surrogate, and why a writer refuses a row whose key does, as [Keyed-list batches](#keyed-list-batches) says: the refusal is of the row, and a string is still written whatever it holds.

| Value | Bytes |
| --- | --- |
| A lone high surrogate, U+D800 | `03 ef bf bd` |
| A lone low surrogate, U+DC00 | `03 ef bf bd` |
| U+DC00, then U+D800 | `06 ef bf bd ef bf bd` |
| `a`, U+D800, `b` | `05 61 ef bf bd 62` |

A reader is strict. It rejects a string whose bytes are not well-formed UTF-8. It never replaces anything with U+FFFD, with the one exception below. A U+FFFD it reads is the three bytes `ef bf bd` in the input, like any other character, except on a runtime of that exception, where a U+FFFD can also be a U+0000 of the input.

The exception: a runtime whose string type cannot hold U+0000, such as a C string, which ends at its first U+0000, reads each U+0000 as U+FFFD. It does not reject the string or cut it short. A runtime whose string type holds U+0000 needs no exception, and keeps each U+0000 it reads. The replacement loses information: a string with a U+0000, read on such a runtime, is not the string that was written. So a keyed-list row key never contains U+0000, as [Rows and keys](contracts.md#rows-and-keys) says, and a writer refuses a row whose key does, as [Keyed-list batches](#keyed-list-batches) says.

In C#, `OahuWriter.WriteString` throws `ArgumentNullException` for `null`. A string's UTF-8 bytes, its length and the bytes written before it must fit in the writer's buffer, which holds at most `Array.MaxLength` bytes; beyond that, the writer throws `InvalidOperationException` and writes nothing. That limit is below the largest count, so a string the writer writes always has a valid length.

Notes for implementers. On the JVM, the default conversions do not follow these rules: `String.getBytes(UTF_8)` writes `?` for a lone surrogate, and `String(bytes, UTF_8)` silently replaces ill-formed bytes with U+FFFD. So a Kotlin codec must encode with a `CharsetEncoder` set to replace malformed input with the bytes `ef bf bd`. It must not decode with `String(bytes, UTF_8)`: it either checks the bytes itself against the well-formed sequences of the Unicode Standard (table 3-7), or decodes with a `CharsetDecoder` set to report errors. The Kotlin runtime does the first, because the decoder costs a call into the platform's converter for every string. A Swift string cannot hold a lone surrogate, so a Swift writer has nothing to replace. A Swift reader must not decode through a NUL-terminated C string, because U+0000 is an ordinary character.

In Swift, `try writer.writeString(value)` writes the UTF-8 byte count and payload. `try reader.readString()` validates the count, the available bytes and the UTF-8 in that order. If validation fails, the reader reports the offset of the length prefix and leaves the cursor there. Both codecs preserve embedded U+0000, leading U+FEFF and the original Unicode scalar sequence.

## Instants and durations

An instant is a point in time. It is written as a `long`: the number of milliseconds since the Unix epoch, 1970-01-01T00:00:00Z. A negative value is before the epoch.

A writer rounds a fraction of a millisecond down, towards the earlier time. This holds before 1970 too: 0.9999 ms after the epoch is written as 0, and 0.5 ms before it, 1969-12-31T23:59:59.9995Z, is written as -1, not 0.

An instant has no offset or time zone. Two values for the same instant with different offsets, such as 15:00 at +00:00 and 05:00 the next day at +14:00, are written the same. A reader produces the instant in UTC.

The valid instants are those from 0001-01-01T00:00:00Z to 9999-12-31T23:59:59.999Z: from -62,135,596,800,000 to 253,402,300,799,999 milliseconds. A reader rejects a value outside this range, even when the `long` itself is well formed.

| Instant | Milliseconds | Bytes |
| --- | --- | --- |
| 1970-01-01T00:00:00Z, the epoch | 0 | `00` |
| 1970-01-01T00:00:00.001Z | 1 | `02` |
| 1969-12-31T23:59:59.999Z | -1 | `01` |
| 2025-11-02T15:00:00.123Z | 1,762,095,600,123 | `f6 c7 a8 d1 c8 66` |
| 0001-01-01T00:00:00Z, the earliest | -62,135,596,800,000 | `ff df e6 a2 e2 a0 1c` |
| 9999-12-31T23:59:59.999Z, the latest | 253,402,300,799,999 | `fe ef fe a1 fa 9d 73` |

A duration is a length of time. It is written as a `long`: a number of ticks of 100 nanoseconds. A negative value is a negative duration. Every `long` is a valid duration.

| Duration | Ticks | Bytes |
| --- | --- | --- |
| Zero | 0 | `00` |
| One tick | 1 | `02` |
| Minus one tick | -1 | `01` |
| One millisecond | 10,000 | `a0 9c 01` |
| One day | 864,000,000,000 | `80 80 ce a6 a5 32` |
| `TimeSpan.MaxValue` | 9,223,372,036,854,775,807 | `fe ff ff ff ff ff ff ff ff 01` |
| `TimeSpan.MinValue` | -9,223,372,036,854,775,808 | `ff ff ff ff ff ff ff ff ff 01` |

In C#, `OahuWriter.WriteInstant` takes a `DateTimeOffset`, and `OahuReader.ReadInstant` returns one with an offset of zero. Every `DateTimeOffset` is in the valid range, so the writer never writes an instant that a reader rejects. `OahuWriter.WriteDuration` and `OahuReader.ReadDuration` use a `TimeSpan`, whose ticks are exactly the wire value, so every `TimeSpan` round-trips exactly.

The [Kotlin runtime](../src/android/oahu-runtime) uses `java.time.Instant`. Its writer rounds down to a whole millisecond and refuses instants outside years 0001 through 9999 UTC. For durations, `readDurationTicks` and `writeDurationTicks` keep the signed tick count as a `Long` so even the two ends of the `TimeSpan` range round-trip exactly.

The format fixes only the bytes and the valid range. A writer must never write an instant outside the range. Each native codec specifies how it handles values outside that range.

In Swift, `readInstant()` and `writeInstant(_:)` use Foundation’s `Date`. An invalid wire instant leaves the reader at the start of the field. The writer refuses a nonfinite date or a date outside UTC years 0001 through 9999 of the proleptic Gregorian calendar before appending bytes. The first valid instant, 0001-01-01T00:00:00Z, is `Date(timeIntervalSince1970: -62_135_596_800)`. Foundation's Gregorian calendar follows the Julian calendar before 1582-10-15, so that calendar and `Date.description` show it as 0001-01-03. The writer refuses `Date.distantPast` and any date that Foundation shows on 0001-01-01 or 0001-01-02 UTC. To mean "never", use a nullable instant, declared `DateTimeOffset?` in the contract and `Date?` in Swift, not a sentinel date. Swift’s `readDurationTicks()` and `writeDurationTicks(_:)` use an `Int64` count of 100-nanosecond ticks, preserving the full range of a C# `TimeSpan`. `readDuration()` and `writeDuration(_:)` use a `Swift.Duration`, which holds every count of ticks exactly, so every wire duration reads without loss and writes back to the same bytes. The writer rounds a part of a tick down, towards negative infinity, as it rounds an instant's part of a millisecond: one nanosecond is 0 ticks and minus one nanosecond is -1. It refuses a duration whose ticks do not fit an `Int64` with `OahuWriteError.durationOutOfRange`, before appending bytes.

A Swift `Date` is a `Double` of seconds since 2001-01-01T00:00:00Z. Across the valid range, neighbouring `Date` values are at most 2^-15 seconds apart, so every millisecond has its own nearest `Date`. To write a `Date`, take the nearest millisecond. If that millisecond converts back to the same `Date`, write it. Otherwise, write the millisecond rounded down. To read, convert the millisecond to the nearest `Date`.

A Kotlin `kotlin.time.Duration` is exact to the nanosecond up to 4,611,686,018,426,999,999 nanoseconds, about ±146 years. Beyond that it holds whole milliseconds, cut towards zero, so up to 9,999 ticks are lost. `TimeSpan.MaxValue` and `TimeSpan.MinValue` arrive 5,807 and 5,808 ticks closer to zero. Two more traps: multiplying ticks by 100 to get nanoseconds overflows a `Long` beyond 92,233,720,368,547,758 ticks, about ±292 years, and `inWholeNanoseconds` saturates beyond about ±292 years. A Kotlin codec that must keep every tick keeps the count as a `Long`.

## Days and times of day

A day is a calendar day: a year, a month and a day of the month, with no time of day and no time zone. It is written as an `int`: the number of days since 1970-01-01. A negative value is a day before it.

The calendar is the proleptic Gregorian calendar: the Gregorian rule for leap years applies to every year, including the years before 1582, when that calendar was introduced. So 1582-10-10 is a day, and 1500 is not a leap year.

The valid days are those from 0001-01-01 to 9999-12-31: from -719,162 to 2,932,896 days. A reader rejects a value outside this range, even when the `int` itself is well formed.

| Day | Days | Bytes |
| --- | --- | --- |
| 1970-01-01 | 0 | `00` |
| 1970-01-02 | 1 | `02` |
| 1969-12-31 | -1 | `01` |
| 2024-02-29, a leap day | 19,782 | `8c b5 02` |
| 0001-01-01, the earliest | -719,162 | `f3 e4 57` |
| 9999-12-31, the latest | 2,932,896 | `c0 82 e6 02` |

A time of day is a reading of a clock, from midnight to the last tick before the next midnight, with no day and no time zone. It is written as a `long`: the number of ticks of 100 nanoseconds since midnight, the tick of a duration. There is no 24:00 and no leap second.

The valid times of day are those from 0 to 863,999,999,999 ticks. A reader rejects a value outside this range, even when the `long` itself is well formed.

| Time of day | Ticks | Bytes |
| --- | --- | --- |
| 00:00, midnight | 0 | `00` |
| One tick after midnight | 1 | `02` |
| 09:15 | 333,000,000,000 | `80 88 c6 85 b1 13` |
| 12:00, noon | 432,000,000,000 | `80 80 a7 d3 92 19` |
| 23:59:59.9999999, the latest | 863,999,999,999 | `fe ff cd a6 a5 32` |

Neither is a point in time. The instant at which a day starts, or at which a clock shows a time of day, depends on a time zone, and the format carries none. A value that means a point in time is an [instant](#instants-and-durations).

In C#, `OahuWriter.WriteDay` takes a `DateOnly`, and `OahuReader.ReadDay` returns one. `OahuWriter.WriteTime` and `OahuReader.ReadTime` use a `TimeOnly`, whose ticks are exactly the wire value. Every `DateOnly` and every `TimeOnly` is in the valid range, so the writer never writes one that a reader rejects, and each round-trips exactly.

In Swift, a day is an `OahuDay` and a time of day is an `OahuTime`, both in `OahuRuntime`. Each holds only a value in the valid range, so `writeDay(_:)` and `writeTime(_:)` refuse nothing. `readDay()` and `readTime()` throw `OahuFormatError` with reason `.dayOutOfRange` or `.timeOutOfRange` for a value outside the range, and leave the reader at the start of the field. `OahuDay` counts days itself and does not use a Foundation `Calendar`: Foundation's Gregorian calendar follows the Julian calendar before 1582-10-15, so it counts 719,164 days from 0001-01-01 to 1970-01-01, two more than the format's 719,162.

The [Kotlin runtime](../src/android/oahu-runtime) uses `java.time.LocalDate` and `java.time.LocalTime`, whose calendar is the proleptic Gregorian one. Its writer refuses a day outside years 0001 through 9999. A `LocalTime` holds nanoseconds, and the writer rounds a part of a tick down, so the last 1 to 99 nanoseconds of a time of day are not written.

## Colors

A color is four bytes: its red, green, blue and alpha components, in that order, one byte each, from `00` to `ff`. The red, green and blue components are sRGB. The alpha is the color's opacity, from `00`, fully transparent, to `ff`, fully opaque, and it is straight, not premultiplied: the red, green and blue are the color's own, whatever its alpha. A color has no length and no variable-length integer. Like a double, it is always the same size.

| Value | Bytes |
| --- | --- |
| Transparent black, the C# `default` | `00 00 00 00` |
| Opaque black | `00 00 00 ff` |
| Opaque white | `ff ff ff ff` |
| Opaque red | `ff 00 00 ff` |
| Opaque green | `00 ff 00 ff` |
| Opaque blue | `00 00 ff ff` |
| Red at half opacity | `ff 00 00 80` |
| Transparent white | `ff ff ff 00` |
| Red 18, green 52, blue 86, alpha 128 | `12 34 56 80` |

Every four bytes are a valid color. A writer writes the components it is given, and a reader produces the components it read; neither changes one. So a transparent color keeps its red, green and blue: transparent white and transparent black are different colors, although neither can be seen, and red at half opacity is `ff 00 00 80`, not the premultiplied `80 00 00 80`. A reader rejects a color only when fewer than four bytes remain.

In C#, a color is an `OahuColor`, in the `AdamE.Oahu` namespace, as [Contracts](contracts.md#colors) says. `OahuWriter.WriteColor` writes one and `OahuReader.ReadColor` reads one. Both allocate nothing, and every `OahuColor` round-trips exactly. `OahuColor` is not a record: its codec is these two methods alone, and it adds no nesting depth.

In Swift, `OahuColor(red:green:blue:alpha:)` takes four `UInt8` components. Omitting alpha produces an opaque color. `writeColor(_:)` writes those bytes unchanged, and `readColor()` returns the same components even when alpha is zero. A truncated color throws `OahuFormatError` with reason `.truncatedColor` and leaves the cursor at the start of the color.

The format fixes only the bytes. How a native codec turns the four bytes into its platform's own color type, and that type back into four bytes, is specified with that codec.

## Bytes

A bytes value is a run of bytes of any content, such as an image or a file. It is its length as a count, then that many bytes, unchanged. There is no terminator.

The bytes are not text, and a reader checks nothing about them. So every run of bytes is a valid value, including one that is not well-formed UTF-8, and a reader produces exactly the bytes that were written.

A reader reads the length as a count first, and only then compares it with the bytes that remain, as [Counts](#counts) says. So a length above 2,147,483,647 is rejected as a count that is too large, whatever follows.

| Value | Bytes |
| --- | --- |
| The empty value | `00` |
| One byte, `00` | `01 00` |
| `de ad be ef` | `04 de ad be ef` |
| `c3 28`, which is not well-formed UTF-8 | `02 c3 28` |
| 128 bytes of `ab` | `80 01`, then 128 bytes of `ab` |

The empty value is one byte, its length, so a bytes value always takes at least one byte, as an item of a [list](#lists) must. A nullable bytes value that is present and empty is `01 00`, and an absent one is `00`: they are different values.

The format sets no limit on a value's length below the largest count. A message holds the whole value, so a large one is copied whole each time it is written and each time it is read.

In C#, a bytes value is an `OahuBytes`, in the `AdamE.Oahu` namespace, as [Contracts](contracts.md#bytes) says. `OahuWriter.WriteBytes` writes one, and `OahuReader.ReadBytes` reads one into an array of its own, so the value does not keep the message's buffer. A value's bytes, its length and the bytes written before it must fit in the writer's buffer, which holds at most `Array.MaxLength` bytes; beyond that, the writer throws `InvalidOperationException` and writes nothing. That limit is below the largest count, so a value the writer writes always has a valid length.

In Swift, a bytes value is a `Foundation.Data`. `try writer.writeBytes(value)` writes the count and the bytes, from the value's own first index, so a slice of a `Data` is written as the bytes it holds. A `Data` can be longer than the largest count, and the writer refuses one that is, with `OahuWriteError.countTooLarge`, before any of its bytes. `try reader.readBytes()` validates the count and the available bytes in that order, and returns a `Data` that holds a copy of the bytes and starts at index 0. A length larger than the bytes left throws `OahuFormatError` with reason `.bytesLengthExceedsBytes`, and leaves the reader at the length.

The [Kotlin runtime](../src/android/oahu-runtime) has a type of its own, `OahuBytes`, which never changes and is equal to another when their bytes are equal. A `ByteArray` is equal only to itself, so a generated `data class` that held one would not compare by its content. `writeBytes` writes the count and the bytes. `readBytes` reads the value into an array of its own. A length larger than the bytes left throws `OahuFormatException` with the code `bytes-length-exceeds-bytes`, and leaves the reader at the length.

## Nullable values

A nullable value is one presence byte, then the value when it is present. The presence byte is `00` when the value is absent and `01` when it is present. An absent value has no more bytes. A present value is written as a value of its type would be without the presence byte.

| Value | Bytes |
| --- | --- |
| An absent `int` | `00` |
| The `int` 5 | `01 0a` |
| An absent string | `00` |
| The string `x` | `01 01 78` |
| The empty string | `01 00` |
| The double 1.5 | `01 00 00 00 00 00 00 f8 3f` |

The type of a nullable value is never itself nullable, so a nullable value always has exactly one presence byte.

A reader rejects any presence byte other than `00` and `01`, such as `02` or `ff`.

A value whose type is not nullable has no presence byte, so the format has no bytes for a null there, and a writer refuses one. In C#, a string, a record class or a union whose type has no `?` can still be null when the program runs. A codec passes each one it reads to `OahuWriter.NotNull`, with where the value is, and writes what the call returns. For a null, the call throws `OahuFaultException` with a message that names the place, such as `PartRow.Name is null. A value whose type has no ? is never null.`

In C#, `OahuWriter.WritePresence` writes the presence byte and `OahuReader.ReadPresence` reads it. After `true`, the caller writes or reads the value itself.

In Swift, call `writePresence(value != nil)` and write the payload with its usual codec when the optional has a value. On read, `try reader.readPresence()` returns whether a payload follows. A missing or invalid flag throws `.invalidPresence` at the flag’s offset and leaves the cursor there. After a valid flag, a payload error identifies the payload’s own offset.

## Lists

A list is the number of its items as a count, then each item in order. Each item is written as a value of the item type would be. There is nothing between the items and nothing after the last one.

| Value | Bytes |
| --- | --- |
| An empty list | `00` |
| The `int`s 1 and 2 | `02 02 04` |
| The strings `a` and `bc` | `02 01 61 02 62 63` |
| The booleans false, true, false | `03 00 01 00` |
| One double, 1.5 | `01 00 00 00 00 00 00 f8 3f` |
| 128 booleans | `80 01`, then 128 bytes of `00` or `01` |

Every item of a list takes at least one byte. The [contract rules](contracts.md#rules-for-values) forbid an item type whose values are no bytes: a record that is no bytes, as [Records](#records) defines it, and the [no-value type](#the-no-value-type). So a list's count is never larger than the number of bytes left after it, and a reader rejects a count that is. A reader must check this before it makes room for the items. It reads the count as a count first, and only then compares it with the bytes that remain, as [Counts](#counts) says. So a count above 2,147,483,647 is rejected as a count that is too large, whatever follows. The check guarantees that one list's array of items has no more items than there are bytes left after its count, so a message of a few bytes cannot make a reader allocate a list of two billion items. It does not by itself bound the total a reader allocates, because lists nest inside each other and inside records. The [nesting depth](#nesting-depth) bounds that total. Let L be the largest number of lists that can enclose a value with no record or union between them; the type fixes it, such as 1 for a record with a list of itself and 2 for a list of lists. A byte of the input lies inside at most 64 records and unions, so it lies inside at most 65 × L lists: up to L outside the outermost record, and up to L inside each of the 64. The items of one list start at different bytes, so a byte is the first byte of at most one item of each list around it. So a reader creates at most 65 × L list items for each byte of input, whatever the input. What each list item allocates is fixed by its type, so the total a reader allocates is linear in the size of the input. A [keyed-list batch](#keyed-list-batches)'s array of operations likewise has at most one entry for each byte left after its count, so a batch keeps the total linear too.

Lists nest. An item can be any value: a list, a nullable value, a string and so on. An inner list is its own count and items, and an absent item is its presence byte alone.

| Value | Bytes |
| --- | --- |
| A list of three lists of `int`s: empty, then 1, then 2 and 3 | `03 00 01 02 02 04 06` |
| A list of nullable strings: absent, `x`, the empty string, absent | `04 00 01 01 78 01 00 00` |

In C#, a list is an `OahuList<T>`, the list type of a contract value, in the `AdamE.Oahu` namespace, as [Contracts](contracts.md#lists) says. `OahuWriter.WriteList` takes one and `OahuReader.ReadList` returns one. Both take a delegate that writes or reads one item. Pass a method group of a static method or a `static` lambda, so the delegate is created once. `ReadList` requires each item reader to advance the supplied reader past the start of that item. The same rule applies to each row reader in `ReadBatch`. If the delegate returns without advancing the reader, the enclosing method throws `InvalidOperationException` at the affected item or row. Pass the reader by `ref` when a helper consumes a value. `ReadList` returns a list over an array of exactly the count's length, which the list owns, so the array is not copied and nothing else can reach it. It allocates nothing else, apart from what the delegate allocates for the items, and an empty list allocates nothing. `WriteList` allocates nothing, and the list is immutable, so it cannot change while it is written. After each item, it throws `InvalidOperationException` if that item wrote no bytes, even when other items wrote more than one, so every list it writes passes a reader's count check. It also throws `InvalidOperationException` if the delegate reset the writer. If the delegate throws, or `WriteList` does, the exception propagates. The writer's contents are then unspecified, so reset it before writing another message.

## Records

This page writes a record in a short notation: `record Item(string Name, int Quantity)` stands for the C# positional record `public sealed record Item(string Name, int Quantity);`, or a positional `readonly record struct` with the same parameters, which has the same bytes. The [contract rules](contracts.md#rules-for-values) say which records, enums and unions a contract may declare. This page fixes only their bytes. Where it says the contract rules forbid something, the format gives it no bytes.

A record's fields are the parameters of its own primary constructor, in the order they are declared. Nothing else is a field:

- An instance property declared in the record's body is not a field and is never written. The contract rules forbid a record whose state is not all in its fields, so such a property is computed from them each time it is read and has no storage of its own.
- A parameter of a union's primary constructor is not a field of a case. A case's fields are its own parameters. When it passes one of them on to its union, as `Header` passes `Key` in [Unions](#unions), the value is written once, as the case's field. The contract rules require a case to pass each of its union's parameters its own parameter of the same name and type, so nothing the union's parameters hold is missing from the case's fields. No other record derives from a record.

A record is its fields in order, each written as a value of its type would be. There is nothing before the first field, between two fields or after the last one. Field names, numbers and types are never written, so a reader must know the record's fields and their order.

For these types:

```text
record Item(string Name, int Quantity, bool Done, double? Weight);
record Empty();
record Tagged(Empty Marker, int Value);
record Pair(Empty First, Empty Second);
```

| Value | Bytes |
| --- | --- |
| `Item("Milk", 2, true, null)` | `04 4d 69 6c 6b 04 01 00` |
| `Item("", -1, false, 1.5)` | `00 01 00 01 00 00 00 00 00 00 f8 3f` |
| `Empty()` | No bytes |
| `Pair(Empty(), Empty())` | No bytes |
| `Tagged(Empty(), -1)` | `01` |
| A present `Empty` as an `Empty?` | `01` |
| A list of `Pair?`: present, absent | `02 01 00` |

A field that is a record is that record's fields, in its place.

A record is no bytes when all its fields are no bytes: a record with no fields, such as `Empty`, or one whose fields are all records that are no bytes, such as `Pair`. Apart from the value of the [no-value type](#the-no-value-type), which is never part of another value, every other value is at least one byte: a boolean, a number, an instant, a duration, a color, a string, an enum, a list, a union and a nullable value each are, and so is a record with at least one field that is. A cycle made only of record fields has no value that ends: a record that holds its own type as a field, or holds it through other records' fields, as in `record A(B Next)` with `record B(A Next)`, with no list, nullable value or union on the way. No value of such a type can be built, and the contract rules forbid the cycle, so this rule never has to decide one. An implementation that works out whether a record is no bytes can rely on that.

So any type can be the item type of a list except a record that is no bytes and the no-value type, and every list item is at least one byte, as [Lists](#lists) requires. A record that is no bytes can be a field, as in `Tagged`. A nullable value of it is one byte, its presence byte, so it can be a list item, as in the list of `Pair?`.

## The no-value type

The no-value type has exactly one value, which carries nothing. A contract uses it for events that have nothing to say but that they happened, such as a stream of moments when a document was saved. In C# it is `OahuUnit`, in the `AdamE.Oahu` namespace, and its value is `OahuUnit.Value`.

Its value is no bytes. So an events message of the no-value type is an empty message, and each empty message is one occurrence. A reader of it reads nothing. The message must then have ended, as for any message: a byte left over makes it malformed.

| Value | Bytes |
| --- | --- |
| The value | No bytes |

The [contract rules](contracts.md#rules-for-values) allow the no-value type only as the whole type of an events stream. It is never the type of a state, a list's items, a nullable value, a record's field, a union case's field or a method's argument, so the format defines no encoding for it in any of those places. As a list's item type it would break the rule of [Lists](#lists) that every item is at least one byte. As a nullable value it would be its presence byte alone, but the contract rules forbid that too. A record with no fields, which [Records](#records) describes, is no bytes too, but it is a record: the contract rules allow it wherever a record is allowed, except as a list's item type.

The no-value type is neither a record nor a union, so it adds no nesting depth. Its codec writes nothing and reads nothing, so `OahuWriter` and `OahuReader` have no method for it.

## Enums

An enum is the index of its value, written as a variable-length integer. An enum's declared values are its named members. The index is a value's position among them, in the order they are declared, counting from 0, whatever their numbers. An enum's numeric values and the names of its values are never written.

An enum has at least one declared value, and no two of its declared values have the same number. The contract rules forbid an enum with no members, an enum with an alias (a member with the same number as another, such as `B = A`), and a `[Flags]` enum. So each declared value has exactly one index.

For `enum Priority { High = 10, Low = 5, Normal = 7 }`:

| Value | Bytes |
| --- | --- |
| `High`, index 0 | `00` |
| `Low`, index 1 | `01` |
| `Normal`, index 2 | `02` |
| An absent `Priority?` | `00` |
| `Normal` as a `Priority?` | `01 02` |
| A list of `Normal`, `High`, `Low`, `Normal` | `04 02 00 01 02` |
| `High`, read from a longer form of index 0 | `80 00`, which a reader accepts; a writer writes `00` |

An index of 128 or more takes two bytes or more: the value at index 128 of a larger enum is `80 01`.

A value that is not exactly one declared value has no index: a number that no member has, such as `(Priority)8`, or a combination of members, such as `Priority.High | Priority.Low`, which is 15. A writer refuses it and writes nothing. In C#, an enum's codec calls `OahuWriter.ThrowUndeclaredEnumValue` for it, before it writes anything. The call throws `OahuFaultException`, which is an `InvalidOperationException`, with a message that names the enum and gives the value's number, such as `Priority has no member with the number 8. An enum's value is one of its members.`

A reader rejects an index that is not below the number of the enum's declared values. A writer never writes one. A reader accepts an index in a longer form than the shortest, as it does any variable-length integer.

## Unions

A union is a value of one of a fixed set of records, its cases. This page writes `union Screen = Loading() | Failed(string Message) | Ready(Point Origin, OahuList<int> Values)` for this C# shape, an abstract record with its cases nested directly in it:

```csharp
public abstract record Screen
{
    public sealed record Loading() : Screen;
    public sealed record Failed(string Message) : Screen;
    public sealed record Ready(Point Origin, OahuList<int> Values) : Screen;
}
```

A union's cases are the records declared directly inside its abstract record that derive from it, in the order of those declarations. A record nested more deeply cannot derive from the union and has no case index. A union has at least one case. A case's fields are the parameters of its own primary constructor, as for any record.

A union is the index of its case, written as a variable-length integer, then that case's fields. The index is the case's position among the union's cases, counting from 0. The case's fields are written as a record's are: in order, with nothing before, between or after them. A case with no fields is its index alone. A union with one case still writes the index, which is always 0. Case names are never written.

For these types:

```text
record Point(int X, int Y);
union Screen = Loading() | Failed(string Message) | Ready(Point Origin, OahuList<int> Values);
union Wrapper = Only(int Value);
```

| Value | Bytes |
| --- | --- |
| `Loading()` | `00` |
| `Failed("x")` | `01 01 78` |
| `Ready(Point(1, -1), [1, 3])` | `02 02 01 02 02 06` |
| `Ready(Point(0, 0), [])` | `02 00 00 00` |
| A list of `Screen`s: `Loading()`, `Loading()` | `02 00 00` |
| An absent `Screen?` | `00` |
| `Loading()` as a `Screen?` | `01 00` |
| `Only(1)`, a `Wrapper` | `00 02` |

The abstract record of a union can have parameters of its own, such as `Key` here:

```csharp
public abstract record Row(string Key)
{
    public sealed record Header(string Key, string Title) : Row(Key);
    public sealed record Line(string Key, string Text) : Row(Key);
}
```

The union's own parameters are not written. Each case's fields are its own parameters, so `Header`'s fields are `Key` and `Title`, and its `Key` is written once, as its first field: `Header("h", "Today")` is `00 01 68 05 54 6f 64 61 79`.

A case is written only as part of its union, with its index. The contract rules forbid a case type on its own, as the type of a field, a list's items, a nullable value, a stream or a method's argument; the union goes there, or a separate record with the same fields. So the format gives a case type on its own no bytes.

A value of a type that derives from the union's abstract record and is none of its cases has no index. The contract rules forbid such a type where the analyzer can see it, so only an assembly that references the union's can declare one. A writer refuses the value and writes nothing of it. In C#, a union's codec calls `OahuWriter.ThrowNotACase` for it, which throws `OahuFaultException` with a message that names the union and the value's type, such as `Screen has no case App.Screens.Paused. A union's value is one of its cases.`

A reader rejects an index that is not below the number of the union's cases. A writer never writes one. A reader accepts an index in a longer form than the shortest: `80 00` is read as index 0, `Loading()`.

Adding, removing or reordering a record's fields, an enum's values or a union's cases changes what existing bytes mean. That is why both sides of an app are generated together from one contract, and the contract hash checks that they were. The contract hash is a 64-bit hash of the contract's signature, which both sides carry and compare when a screen connects; [Architecture](architecture.md#the-wire-format-and-the-fixed-interface) describes it.

In C#, `OahuWriter.WriteIndex` writes the index of an enum's value or a union's case, and `OahuReader.ReadIndex` reads it. Both take the number of the type's values or cases. `WriteIndex` throws `ArgumentOutOfRangeException` for an index that is negative or not below that number, and both throw it for a number below 1, since a type with no values or cases has no value to write. `ReadIndex` throws `OahuFormatException` for an index that is not below the number, so the codec that maps the index to its value or case never sees one out of range. An enum's codec calls only these. A union's codec calls `EnterNested`, then the index method, then reads or writes the case's fields, then calls `ExitNested`, as [Nesting depth](#nesting-depth) says.

## Keyed-list batches

A keyed list's message is a batch: a list of operations, `ListOp<T>`, as [Keyed lists](contracts.md#keyed-lists) describes. Each operation is one of five cases, and its rows are of the list's row type, a record or a union with a `Key` field.

A batch is the number of its operations as a count, then each operation in order. An operation is its tag, then its payload. The tag says which operation it is, and is written as a variable-length integer, as an enum's index is: it is the operation's position in this table, counting from 0. The payload is the operation's indexes and row, in the order of the table, with nothing before, between or after them. Each index is written as a count. A row is written as a value of its type would be. There is nothing between the operations and nothing after the last one. Case names are never written.

| Operation | Tag | Payload |
| --- | --- | --- |
| `Insert(Index, Item)` | 0 | `Index`, then `Item` |
| `Remove(Index)` | 1 | `Index` |
| `Move(From, To)` | 2 | `From`, then `To` |
| `Replace(Index, Item)` | 3 | `Index`, then `Item` |
| `Clear()` | 4 | Nothing |

A tag is from 0 to 4, so a writer writes it as one byte, `00` to `04`. A reader accepts a tag in a longer form than the shortest, as it accepts an enum's index: `80 00` is read as tag 0, an insert, and `84 00` as tag 4, a clear.

For these types, the first in the notation of [Records](#records) and the second as in [Unions](#unions):

```text
record TaskRow(string Key, string Text, bool Done);
union Row = Header(string Key, string Title) | Line(string Key, string Text);
```

Both are rows, as [Rows and keys](contracts.md#rows-and-keys) says: `TaskRow` and each case of `Row` implement `IOahuKeyed` through their `Key`. `TaskRow("a", "Milk", false)` is `01 61 04 4d 69 6c 6b 00`, and `TaskRow("b", "Eggs", true)` is `01 62 04 45 67 67 73 01`.

| Value | Bytes |
| --- | --- |
| A batch of `Insert(0, TaskRow("a", "Milk", false))` | `01 00 00 01 61 04 4d 69 6c 6b 00` |
| A batch of `Remove(2)` | `01 01 02` |
| A batch of `Move(0, 2)` | `01 02 00 02` |
| A batch of `Replace(1, TaskRow("b", "Eggs", true))` | `01 03 01 01 62 04 45 67 67 73 01` |
| A batch of `Clear()` | `01 04` |
| `Clear()`, `Insert(0, TaskRow("a", "Milk", false))`, `Insert(1, TaskRow("b", "Eggs", true))`, `Move(1, 0)`, `Replace(1, TaskRow("a", "Milk", true))`, `Remove(0)` | `06 04 00 00 01 61 04 4d 69 6c 6b 00 00 01 01 62 04 45 67 67 73 01 02 01 00 03 01 01 61 04 4d 69 6c 6b 01 01 00` |
| A batch of `Row`s: `Insert(0, Header("h", "Today"))` | `01 00 00 00 01 68 05 54 6f 64 61 79` |
| A batch of `Row`s: `Replace(0, Line("l", ""))` | `01 03 00 01 01 6c 00` |

An index of 128 or more takes two bytes or more: a batch of `Remove(128)` is `01 01 80 01`.

A keyed-list subscription replay is one batch containing a `Clear()` followed by an `Insert` of each row, in order, at indexes 0, 1, 2 and on. For an empty list, the replay is a `Clear()` alone.

| Value | Bytes |
| --- | --- |
| The replay of a list of `TaskRow("a", "Milk", false)` and `TaskRow("b", "Eggs", true)` | `03 04 00 00 01 61 04 4d 69 6c 6b 00 00 01 01 62 04 45 67 67 73 01` |
| The replay of an empty list | `01 04` |

A batch has at least one operation. A delivered batch is never empty, and an empty list is replayed as a `Clear()`, so a batch with no operations is never sent, and the format gives it no bytes. A writer refuses a batch with no operations. A reader rejects a batch whose count is 0. So every message of a keyed list is at least two bytes.

Each index is written as a count, so a writer refuses a negative index, as it refuses any negative count. A reader reads an index as a count: it rejects one larger than 2,147,483,647, and accepts a longer form than the shortest.

A row's key is never null, holds no lone surrogate and holds no U+0000, as [Rows and keys](contracts.md#rows-and-keys) says. A writer refuses an insert or a replace whose row's key holds a lone surrogate or U+0000. A lone surrogate would be written as U+FFFD, as [Strings](#strings) says, and a runtime whose strings cannot hold U+0000 reads each U+0000 as U+FFFD, so two keys could then arrive as one. A surrogate pair is allowed, and so are U+FFFD itself and an empty key. A reader does not check a key: a key with U+0000 is a well-formed string, and it is read as one.

Every operation takes at least one byte, its tag. So a batch's count is never larger than the number of bytes left after it, and a reader rejects a count that is, as it does a list's count in [Lists](#lists). It reads the count as a count first, and only then compares it with the bytes that remain, as [Counts](#counts) says, and it checks the count before it makes room for the operations. So a count above 2,147,483,647 is rejected as a count that is too large, whatever follows, and a message of a few bytes cannot make a reader allocate room for two billion operations.

A row is never no bytes: its `Key` is a string, and a string is at least one byte. So a list of rows is a list that [Lists](#lists) allows, and an insert or a replace is at least three bytes. The count check does not rely on it, because the tag alone is a byte. In C#, `WriteBatch` checks each row immediately after its writer returns. A row writer that wrote no bytes makes the batch throw `InvalidOperationException`. Reset the writer before reusing it.

The batch's `Count` getter, its indexer and the row's `Key` getter may inspect the writer. If any of them appends bytes, resets the writer, changes its nesting depth or faults it, `WriteBatch` throws `InvalidOperationException` as soon as the accessor returns. A failure in the count getter precedes the batch header. A failure in the indexer or key getter precedes the operation’s tag and row callback.

In Kotlin, `OahuWriter.encode` creates a writer for one message. The writer refuses calls that try to write from a list or batch accessor or a row key callback. A batch whose `size` is zero is refused with the reason `empty-batch` before any byte, whatever it iterates, as Swift refuses one with `.emptyBatch`. A list, or a batch whose `size` is above zero, whose iteration gives more or fewer items than its `size` is refused with `OahuEncodingException` and the reason `list-count-mismatch`, as Swift refuses one with `.listCountMismatch`. If a write fails and the codec catches the exception, `encode` still throws when asked to return the message. A new call to `encode` starts with a fresh writer.

A reader checks only the bytes. It does not check that an index is in range for the list, that a move's indexes are, that an insert adds a key the list does not have, or that a replace keeps the key of the row it replaces. Those depend on the list the batch applies to, so whoever applies the batch checks them there, and refuses the whole batch if one fails, as [Batches](contracts.md#batches) says. A batch whose bytes are well formed is read, whatever its indexes and keys.

A batch and its operations are not records or unions of a contract, so they add no nesting depth, as [Nesting depth](#nesting-depth) says. A row is a record or a union, so a row of a batch is at depth 1, as a record that is a message's value is.

In C#, `OahuWriter.WriteBatch` and `OahuReader.ReadBatch` take a delegate that writes or reads one row, and the row type is an `IOahuKeyed`. Pass a method group of a static method or a `static` lambda, so the delegate is created once. `WriteBatch` reads the batch's `Count` once and allocates nothing. It throws `ArgumentNullException` for a null batch or delegate and `ArgumentException` for an empty batch, before it writes anything. It reads each operation once and checks it just before writing it, before any of its bytes: it throws `ArgumentException` for a null operation, for the null row of an insert or a replace, or for a row whose `Key` is null, holds a lone surrogate or holds U+0000, and `ArgumentOutOfRangeException` for a negative index. For a key with a lone surrogate or U+0000, the message names the operation's position in the batch, and the first such character from the left and its index in the key, in UTF-16 code units; a high surrogate that U+0000 follows is reported as a lone surrogate. Every UTF-16 code unit outside printable ASCII (U+0020 through U+007E) appears in the message as `\uXXXX`. A supplementary character appears as two escapes. Printable ASCII appears as itself, with backslashes and double quotes escaped. The message shows up to 32 code units of the key before the reported one and 32 after it. A cut that would split a surrogate pair shows one fewer code unit at that edge. An unescaped ellipsis marks each cut. An ellipsis in the key appears as `\u2026`. The keyed-list source uses the same rendering when it refuses a key containing a forbidden character. The key check reads each key once and allocates nothing for a valid key. After each row, it throws `InvalidOperationException` if the delegate reset the writer, changed the nesting depth or wrote no bytes. If an operation or its key fails validation, the preceding operations have already been written and the batch has written none of that operation's bytes. Exceptions from the batch's `Count` getter, its indexer, the row's `Key` getter or the row delegate propagate. After any failure, including an accessor that changed the writer, the contents are unspecified and `GetCompletedSpan` refuses them. Call `Reset` before writing another message, as for `WriteList`. `ReadBatch` returns an array of exactly the count's length. Apart from what the delegate allocates for the rows, that array and one `ListOp<T>` for each operation are all it allocates. It throws `InvalidOperationException` when a row leaves the nesting depth different from what it was before that row.

## Nesting depth

A record or union type can contain itself, through a list, a nullable value or a union case, such as `record Node(string Name, OahuList<Node> Children)`. For such a type, the input decides how deep a value nests, so the format limits it.

A value's nesting depth is the number of record and union values that enclose it, counting itself if it is one. Records and unions count because they are the only kinds of value that can contain a value of their own type. Every record and union value counts, including a value of a record type that never contains itself. Lists, nullable values, enums, strings, colors and primitive values do not add depth, and nor do a keyed list's batches and their operations.

Lists add no depth, so what bounds a reader through lists alone is the type. A contract value's type has at most 8 lists, one inside another, as [Lists](contracts.md#lists) says, so between one record or union value and the next a reader goes through 8 lists at most. That is a rule of contracts, not of this format: it makes no bytes invalid, and no reader checks it, since a codec is written for a type, and a type with a ninth list is not a contract value's.

A union value and the case it holds are one level, not two. In a contract a union's cases are records; the union value counts once, the record of its case is not counted again, and the case's fields are at the union's depth. A case is never a value on its own, as [Unions](#unions) says, so a case record is always counted as part of its union.

The largest nesting depth is 64. A value at depth 65 is not valid in the format. A writer refuses to write it, and a reader rejects it as malformed. Every implementation accepts depth 64 and rejects depth 65.

For these types, in the notation of [Records](#records) and [Unions](#unions):

```text
record Point(double X, double Y);
record Node(string Name, Point Origin, OahuList<Node> Children);
record Folder(OahuList<Node>? Nodes);
union Shape = Circle(Point Center, double Radius) | Group(OahuList<Shape> Shapes);
```

| Value | Depth |
| --- | --- |
| A message whose value is a primitive, such as an `int`, or a list of primitives | 0 |
| A `Node` that is the message's value | 1 |
| A field that is a primitive, string, enum, list or nullable value, such as that `Node`'s `Name` or `Children` | The depth of the record that holds it: 1 |
| That `Node`'s `Origin`, a `Point` | 2 |
| A `Node` in its `Children` | 2 |
| A `Node` in the `Children` of that one | 3 |
| The `Origin` of a `Node` at depth 64 | 65, which is not valid, although `Point` never contains itself |
| Each `Node` of a message whose value is a list of `Node`s | 1 |
| A `Node` in the `Nodes` of a `Folder`: a record inside a list inside a nullable value inside a record | The `Folder`'s depth plus 1 |
| A `Shape` that is the message's value | 1 |
| The case a `Shape` holds, and that case's fields, such as a `Group`'s `Shapes` list | The `Shape`'s depth |
| A `Shape` in the `Shapes` of a `Group`: a `Group` inside a `Group` | 2 |
| A `Circle`'s `Center`: a record that is a field of a union's case | The `Shape`'s depth plus 1 |

The limit exists for two reasons. Without it, a reader of a deeply nested value runs out of stack. On most platforms that ends the app with no error to catch, and the depth at which it happens differs with each platform's stack size. With the limit, every platform fails on the same values, with a message. The limit also bounds what a reader allocates, as [Lists](#lists) describes.

A recursive Kotlin codec can use a `DeepRecursiveFunction` and read child values with `callRecursive` inside the reader’s list, nullable, batch and record callbacks. Kotlin then keeps pending reads on the heap and finishes decoding on the thread that owns the message buffer. Each callback must consume its entire value and return to the reader. A non-local return from a list item or batch row skips the check that the item or row consumed at least one byte and can leave the rest of the sequence unread.

The Kotlin conformance writer uses the same approach. A codec can call `callRecursive` inside the writer’s list, nullable, batch and record callbacks. Each callback must write its whole value and return to the writer. Encoding refuses an unfinished composite if a callback returns early from its enclosing function.

Swift codecs recurse on the call stack, once for each record and union around a value and once for each list or nullable value read or written through a closure. The reader and writer call each closure directly. A codec that writes its lists' loops out with `readListCount` and `writeListCount`, and its nullable values with `readPresence` and `writePresence`, takes frames for the records alone; the Swift codecs that the generator emits take this form. The runtime's tests write and read two deep values, 64 records deep. The figures below are the deepest point of the thread's stack each reached, counted from the stack's top, found by filling the unused stack with a pattern before the value and finding the lowest byte changed after it, on a thread large enough to finish. The runtime and the codecs are in the same build, debug or release, as the tests build them. The first value is of a record that holds itself through eight lists. With a closure for each list, it reaches 378 KiB to write the value and 367 KiB to read it in a debug build, and 68 KiB and 67 KiB in a release build. With the loops written out, it reaches 147 KiB and 143 KiB in a debug build, and 27 KiB and 30 KiB in a release build. The second puts a present nullable value around each of the eight lists and around the child. With a closure for each list and nullable value, it reaches 523 KiB to write and 513 KiB to read in a debug build, and 47 KiB and 38 KiB in a release build. With the loops and presence bytes written out, it reaches 261 KiB and 202 KiB in a debug build, and 30 KiB and 29 KiB in a release build. An app's codecs in a debug build take less against the prebuilt runtime, which is optimized, as [Building the Swift runtime for distribution](architecture.md#building-the-swift-runtime-for-distribution) describes: the first value takes 291 KiB to write and 223 KiB to read with closures, and 138 KiB and 125 KiB with the loops written out; the second takes 339 KiB and 290 KiB with closures, and 253 KiB and 184 KiB written out. 512 KiB is the default stack of a secondary thread on Apple platforms, and the tests run these values on a thread asked for that size. The codecs written out fit in it in either direction and build, and so do both closure codecs in a release build and the first value's in a debug build; the smallest margin among them, writing the first value with closures in a debug build, is 134 KiB. In a debug build of the runtime and the codec together, the second value's closure codec reaches within 64 KiB of the end of that thread before its last records start, so it is refused with `.insufficientStack`, as the next paragraph describes, and does not overflow; against the prebuilt runtime it fits, with 173 KiB to spare. A record's frames grow with its fields: a record of 30 fields measured 7.4 KiB for each level to read in a debug build, so a value of such a type 64 deep is refused with `.insufficientStack` on a 512 KiB thread in a debug build, and fits in a release build. The Swift connection, which comes in a later step of milestone 8 of the [roadmap](roadmap.md), decodes on the main thread, whose stack is larger. The [Swift connection](architecture.md#the-swift-connection) decodes each message on the main thread, inside the call that delivers it.

So that a thread with less stack fails with an error and does not overflow, Swift's `nested` checks how much of the current thread's stack is left before it starts a record or union value. With less than 64 KiB left, the reader throws `OahuFormatError` with reason `.insufficientStack` at the offset where the value starts, and stays there; the writer refuses the value with `OahuWriteError.insufficientStack` before any of its bytes, and `encode` refuses the message. The widest level measured, of the second value with a closure for each list and nullable value in a debug build, takes about 8 KiB from one check to the next, so the reserve holds eight such levels. The check finds the thread's stack for each outermost value and keeps it for that value's own thread, whose frame of that value keeps it running until the value ends; on any other thread, or where the kept stack does not hold the current position, it finds the stack again each time. A reader or writer moved out of a value can outlive that frame, and a later thread can have the ended thread's identity; its stack is found again unless it lies within the kept one. In a release build it added about 1.5 nanoseconds to each record read inside a value, and about 2.5 to each outermost value: each batch row and each record of a top-level list is one. This is a limit of the Swift runtime, not a rule of the format: the same message can be read on one thread and not on another, so it is not in [Malformed input](#malformed-input) and no test vector names it. In C#, the one check of the stack is for derived state, as [Derived state](loop.md#derived-state) describes. Freeing a value also takes stack, because Swift releases a value's children recursively, and the check does not cover it: freeing that deepest value took about 120 KiB from the top of the stack in a release build, more than reading it.

For lists of C# record structs, the generated reader uses `ReadListInto` to read each item directly into the array. For nullable record structs, `ReadNullableListInto` reads each presence byte and reuses one heap slot for present values, then copies each completed value into the array.

The generated C# reader can keep constructor arguments aside while it reads nested fields: those of a record or union case with an inline record struct field, and those of one with more than eight fields, or of a record struct, when a field is a list, a record or a union. For a record or union that can contain itself, it keeps them on the heap, in one allocation for each value it reads. This bounds the stack used by earlier inline fields as the reader descends. For any other type, it keeps them in a stack frame of their own, which is on the stack at most once and allocates nothing. Such frames of different types add up along a chain of nested types, so their total is bounded by the number of distinct types on the way and by the nesting depth limit, not by the input. Only very wide inline record structs, of kilobytes each, make that total matter. The reader still reads each field in wire order and calls the primary constructor with those values.

In C#, `OahuFormat.MaxNestingDepth` is the limit. The codec of a record or a union calls `EnterNested` on the writer or the reader before anything of the value, so before a record's first field or a union's case index, and `ExitNested` after its last field. A record with no fields calls them too, and so does a record type that never contains itself. A union's codec calls `EnterNested` once, writes or reads the case index and that case's fields, then calls `ExitNested`; it does not call them again for the case, including a case with no fields. Nothing else counts depth: `WriteList`, `ReadList`, `WriteBatch`, `ReadBatch` and the presence methods do not.

- `OahuWriter.EnterNested` throws `InvalidOperationException` for a value at depth 65, before anything of the value is written. Reset the writer before writing another message.
- `OahuReader.EnterNested` throws `OahuFormatException` for a value at depth 65. Its offset is where that value starts, and the reader stays where it was.
- `ExitNested` throws `InvalidOperationException` on both when no value is entered. Encode a whole message for sending with `OahuWriter.WriteMessage(value, codec)`. It resets the writer, runs the codec and returns bytes only after the codec and the completion checks succeed. If either throws, or `WriteMessage` itself throws for a null codec or a call from inside a codec, list or batch, `GetCompletedSpan` refuses the partial message until reset. Any write method that throws faults the writer the same way, so a caller that encodes manually and catches the exception also gets the refusal, even when the codec exited its nesting in a `finally`. `NotNull`, `ThrowUndeclaredEnumValue` and `ThrowNotACase` are methods of the type and not of a writer, so they mark no writer themselves: inside `WriteMessage`, `WriteList` or `WriteBatch` their refusal faults the writer as any exception from the codec does, and a codec called outside them leaves what it wrote before the refusal. `GetCompletedSpan` checks that every value entered on the writer has been exited and that no `WriteList` or `WriteBatch` call is still running, so calling it from an item writer, a row writer, or a batch's count getter, indexer or row key getter throws. After any write throws, `GetCompletedSpan` refuses the bytes until `Reset`. `OahuReader.EnsureEnd()` checks the reader's own depth. Both throw `InvalidOperationException` if a value is still entered. `OahuWriter.WrittenSpan` can be used to inspect partial bytes.
- `WriteList` and `ReadList` throw `InvalidOperationException` when an item leaves the depth different from what it was before that item, and `WriteBatch` and `ReadBatch` when a row does. Each unbalanced depth is a fault in a codec, not in the input.
- These checks cover list items, batch rows and the end of a message. The writer also checks the batch's count getter, indexer and row key getter. On the writer, the end of a message is checked by `GetCompletedSpan`, including when called by `WriteMessage`; reading `WrittenSpan` checks nothing. A codec that enters without exiting for values that are not list items, such as a record's fields, is not caught where it happens. The depth it leaves behind builds up, and the fault can then be reported as a value nested too deep.
- `OahuWriter.Reset` returns the writer's depth to zero.

## Malformed input

A reader rejects input that is not in the format. It never guesses at a value or skips bytes. Each of these makes a message malformed:

- The input ends inside a variable-length integer.
- A variable-length integer is longer than 10 bytes. A tenth byte with its high bit set makes it longer than 10 bytes, whatever follows, including the end of the input.
- The last byte of a 10-byte integer is greater than `01`, so the value does not fit in 64 bits.
- A count is larger than 2,147,483,647.
- A boolean's byte is neither `00` nor `01`.
- An `int` or a `long` is malformed in any of the ways a variable-length integer is, above.
- An `int`'s zigzag value is larger than 4,294,967,295, so the value does not fit in 32 bits.
- The input ends before a boolean, or inside a double.
- An instant, a duration or a time of day is malformed in any of the ways a `long` is, above.
- An instant is earlier than -62,135,596,800,000 or later than 253,402,300,799,999 milliseconds from the Unix epoch.
- A day is malformed in any of the ways an `int` is, above.
- A day is earlier than -719,162 or later than 2,932,896 days from 1970-01-01.
- A time of day is less than 0 or more than 863,999,999,999 ticks.
- The input ends inside a color.
- A string's length is malformed in any of the ways a count is, above.
- A string's length is larger than the number of bytes left after it. A length larger than 2,147,483,647 is rejected as a count that is too large instead, whatever follows.
- A string's bytes are not well-formed UTF-8. This includes an overlong form, such as `c0 af` for `/`; an encoded surrogate, U+D800 to U+DFFF, such as `ed a0 80`; a code point above U+10FFFF, such as `f4 90 80 80`; a sequence cut short, such as `e2 82` at the end of the string or `c3 28`; a continuation byte (`80` to `bf`) that no lead byte comes before; and the bytes `c0`, `c1` and `f5` to `ff`, which never appear in UTF-8.
- A bytes value's length is malformed in any of the ways a count is, above.
- A bytes value's length is larger than the number of bytes left after it. A length larger than 2,147,483,647 is rejected as a count that is too large instead, whatever follows.
- A presence byte is neither `00` nor `01`, or the input ends before it.
- A list's count is malformed in any of the ways a count is, above.
- A list's count is larger than the number of bytes left after it. A count larger than 2,147,483,647 is rejected as a count that is too large instead, whatever follows.
- An item of a list, a present value, a field of a record or a field of a union's case is malformed in any of the ways a value of its type is.
- An enum's or a union's index is malformed in any of the ways a variable-length integer is, above.
- An enum's or a union's index is not below the number of the type's values or cases.
- A batch's count is malformed in any of the ways a count is, above.
- A batch's count is 0.
- A batch's count is larger than the number of bytes left after it. A count larger than 2,147,483,647 is rejected as a count that is too large instead, whatever follows.
- An operation's tag is malformed in any of the ways a variable-length integer is, above.
- An operation's tag is larger than 4.
- An operation's index is malformed in any of the ways a count is, above.
- The row of an insert or a replace is malformed in any of the ways a value of its type is.
- A record or union value is at nesting depth 65.
- Bytes are left over after the message's value.

In C#, `OahuReader` throws `OahuFormatException` for each of these. Its message says what was wrong and at which byte offset, counted from 0 at the start of the input; its `Offset` property holds the same offset. For a malformed value, the offset is where that value starts; for a string and a bytes value, that is its length, for a list, its count, and for a batch, its count. For an operation's tag that is too large, it is where the tag starts. When a string's bytes are not well-formed, the message also names the offset of the first sequence that is wrong. For bytes left over, it is the first byte not read. A single read call that throws leaves the reader where it was. The exceptions are `ReadList` when an item is malformed, and `ReadBatch` when an operation is: the items or operations before it have been read. When `ReadBatch` rejects a tag, the reader is at the start of that tag. A value made of several parts is read with several calls, so a failure can come after earlier parts have been read; a reader that has thrown is not used again, and the message is rejected as a whole.

## Test vectors

The format's test vectors are in [`tests/conformance/wire-format/vectors.json`](../tests/conformance/wire-format/vectors.json). For many values, the file gives the exact bytes; for many byte sequences, it says that a reader must reject them, and why. Every implementation of the format must pass every vector. The file's [README](../tests/conformance/wire-format/README.md) describes it and what an implementation does with each kind of vector.
