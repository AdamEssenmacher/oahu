# Seam benchmark

Measures what it costs to show a C# view model's values in a native screen two ways, on a device:

- **Oahu.** The contract's generated exporter encodes each change to bytes, the bytes cross once, and the generated Swift or Kotlin model decodes them into native values.
- **Peered.** C# holds a peer of the native model, made by a binding as .NET for iOS and .NET for Android make them, and sets its members. Each call crosses on its own, and each native object C# makes has a peer.

Both are driven by the same native code, hold the same values, and are checked against each other after every case. The record's three transports are also checked one at a time before they are timed: each makes both of its changes, and the model is compared after each with the fields C# holds. The check after the case could not tell them apart, since each ends on the value it started on and the two peered ones change the same model.

## What a sample is

The native driver calls a method and times the call with the device's clock: `model.increment()` on the generated Oahu model, or `handler.increment()` on a C# object the binding exposes to native code. Either way the call enters C#, C# changes the value, and the call returns once the native model holds it. An Oahu call delivers its changes before it returns, and the peered handler has set the native model's members.

| Case | What one call does |
| --- | --- |
| `noop` | Nothing. The call alone. |
| `count` | Changes an `int`. |
| `status` | Changes a record of a string, an `int`, a `bool` and a `double`. Peered does it once with four property sets and once with one call that takes all four. |
| `rows` | Replaces a keyed list's 1,000 rows, each a key, a text and a `bool`. Oahu sends a clear and 1,000 inserts; peered makes 1,000 native rows through peers and sets an array. |
| `document` | Changes a string of 1,048,576 ASCII characters. |
| `blob` | Changes a value of 1,048,576 bytes that are not text. Oahu carries an `OahuBytes`; peered gives the binding a `byte[]` on Android and an `NSData` made from one on iOS. |

For `rows`, `document` and `blob` the driver also times a read of every character or byte of what arrived, apart from the call. A string that crosses is not always in the form the platform reads fastest, and the read is where that shows. On iOS the read is timed twice, as UTF-8 and as UTF-16: a string from Oahu is Swift's own, and one from a peer is an `NSString` that Swift bridges as it is read.

Each case runs its transports in turn, in four blocks each. Before a block C# collects, and the block's first samples are not kept. A sample of the three small cases is 100 calls. The summary gives the time of one call.

On Android the run does three more things, which the iOS run has no need of:

- **It keeps the UI thread on the processor with the highest top frequency.** A phone's processors are of several speeds, and a thread that moves between them takes a different time for the same work.
- **It keeps that processor busy for a fifth of a second before each block.** While C# collects, the UI thread waits, and a block of short calls that starts right after is over before the processor is back at speed. Without this the 1,000 rows read 918 µs timed and 572 µs counted in one run, and two runs of a small case differed by a third or more. With it three runs agree within 6% in every case but the peered megabyte of bytes. That the phone slows the waiting processor is the likely reason, and was not measured.
- **It runs the cases twice and reports the second pass.** The default build compiles on the device, and its first pass is slower for some cases: 1.5 to 1.8 times for the call that does nothing, 1.6 to 1.7 times for Oahu's rows, 1.3 to 1.4 times for Oahu's megabyte of text and 1.3 times for the peered `int`. The other cases are within 12%. The NativeAOT build compiles nothing on the device, and its two passes are within 5% of each other in every case but the megabyte of bytes, where they differ by up to 18%. The summary gives the first pass beside the second.

## Where an Oahu call's time goes

After the cases, the Android run times the parts of an Oahu call apart. A whole call encodes its argument in Kotlin and calls the port, crosses into C#, runs the exporter, which changes the view model and encodes a message, crosses back with the message, and decodes it in Kotlin into the model. Three of those can run with nothing else:

| Part | What runs |
| --- | --- |
| Kotlin: encode and call | The generated model's method, over a port that does nothing. |
| C#: run and encode | The exporter's run, as the Android host calls it, with a sink that does nothing. Timed in C#. |
| Kotlin: decode and apply | The generated model's connection, given a message's bytes. |

The C# part runs on a second view model and exporter that nothing native is connected to, and the bytes the Kotlin part decodes are captured from that exporter. Nothing in the library is changed or instrumented: the exporter, its sink and the port are public.

No part times the crossing itself: the two calls through JNI, and what the binding and the host do at each. The summary gives it as what the whole call takes beyond the three parts, so it also holds whatever differs between the parts run apart and run together. Where a part alone is nearly the whole call, the crossing comes out within the noise of the two, and can come out below zero.

## What a call costs in memory

After the cases are timed, each case's calls run once more to be counted: 20,000 calls of each small case, 200 of `rows` and 100 each of `document` and `blob`, in a block for each transport. A block's calls follow one another with nothing collected by hand between them, as an app makes them. Both sides are collected before a block, and again after it, and that second collection is timed: it is what the block left the collectors to do.

| Figure | Where | What it is |
| --- | --- | --- |
| Time, a call | both | The block's whole time over its calls. Unlike a sample's, it includes every collection the calls set off. |
| C# allocated, collections, paused | both | .NET's own counts: bytes allocated, collections of each generation, and the time collections paused the app. |
| Java allocated, ART collections | Android | ART's own counts, from `Debug.getRuntimeStat`. ART counts allocated bytes a thread's buffer at a time, so a few kilobytes of a block's total are not its own. |
| Global references | Android | The JNI global references .NET holds: before the block, at their highest, and after the collection that follows it. Each peer of a Java object holds one, and Android gives an app 51,200. |
| Native heap, Java heap | Android | Bytes in use, at their highest over the block's start. |
| Footprint | iOS | What iOS holds against the app's memory limit: at its highest over the block's start, and after the collection that follows. |
| Malloc in use | iOS | The bytes of the process's malloc blocks in use, at their highest over the block's start. |

The highest figures are read after every call of `rows`, `document` and `blob` and every 1,000 calls of the small cases, so a peak inside one call is not seen: the 1,000 global references the peered `rows` holds while it makes its rows are disposed before the call returns.

`rows` has a third block, `peered-kept`, in which the peered handler disposes none of its rows' peers and leaves them to the collectors, as code that does not call `Dispose` does. The native model holds the last rows it was given, and on Android their 1,000 peers are still there after the collection that follows the block.

On iOS each counted call is in an autorelease pool of its own, as a call from an app's event is in the event's. Without one, the loop kept every native row the peered handler had made until the block ended, 25 MB of them, which no app does. The timed cases have a pool for each sample, drained inside the sample's time, so what a call autoreleases is released within the time of its sample.

Before a block the driver keeps the processor busy for a fifth of a second, on both platforms. A block here starts after a collection and, on iOS, a wait for the main thread's loop to turn, and without this the iPhone's small cases took about twice as long counted as timed.

## What it leaves out

- **Drawing.** The screen reads none of the values, so nothing is laid out or drawn. Both models store into the platform's own observable state (`@Observable` on iOS, Compose snapshot state on Android), so both pay for a change's notification and neither for what a view does with it.
- **Changes that start in C#.** Every change here answers a native call on the main thread. A change from a timer or from another thread is not measured.
- **Swift's allocations.** Swift has no collector and the run does not count its allocations one by one. On iOS the native side shows only in the time, the footprint and the malloc blocks in use.
- **A device that is short of memory.** Nothing here makes the system reclaim memory or measures what either transport does when it must.
- **Peers of C# classes.** Every peer here is of a native class that C# makes or calls. A C# class that native code holds, as a delegate or a listener is, has a peer of another kind, which the collectors treat differently. The run has one, the handler, and does not vary it.
- **Text that is not ASCII.**

The peered side is given its best case where there is a choice: it disposes each row's peer as soon as the model has the rows, and `status` has a one-call form beside the four property sets.

## Running it

A run needs a device. The iOS build is for `ios-arm64`, which no simulator runs, and `run-android.sh` refuses an emulator.

```sh
./pack.sh
./run-ios.sh DEVICE [default|aot]
./run-android.sh SERIAL [default|aot]
```

`pack.sh` packs the repository's packages into `.work`, which Git ignores, and the apps build from those packages as an app that installs them does. Run it again after a change under `src`.

`default` is the SDK's own Release build and `aot` is NativeAOT. Anything after the form goes to the build, as `-p:TieredCompilation=false` would. A run writes `result.csv`, `host.txt` and `summary.md` to `results/<platform>/<time>-<form>/`, and fails if any check does: the two models holding different values after a case, a transport of the record not making a change, or a failure the host reports. On Android the app goes on after a failure the host reports, so the result is written once, and what the driver gives afterwards does not replace it.

`summarize.py` writes the summary from a `result.csv`. With `--across` and several runs of one build it writes one summary of them all: each time is the median of the runs' medians, with the lowest and the highest run beside it. A memory figure that takes two readings, such as a heap's growth over its start, is worked out within each run before the median is taken.

`run-android.sh` stops with status 3 unless the phone is idle: the app is not running there and the home screen is on top. The phone these results come from is shared, and an install or a launch would spoil another run.

## Results

Three runs of each build on each phone, made on 2026-12-18 with the library as it is at `5b3802a0`. Each figure is the median of the three runs' own medians. The summaries of each build's three runs are in `results/<platform>/`, with the lowest and the highest run beside every time. "Peered against Oahu" below 1 means peered was faster.

### Time

iPhone SE (2nd generation), iOS 27.2.1. The three runs' medians are within 7% of each other in every row but the NativeAOT build's peered call that does nothing, which ran from 54 to 59 ns:

| Case | Oahu, default | Peered, default | Peered against Oahu | Oahu, NativeAOT | Peered, NativeAOT | Peered against Oahu |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `noop` | 892 ns | 80 ns | 0.09× | 770 ns | 56 ns | 0.07× |
| `count` | 2.25 µs | 863 ns | 0.38× | 1.89 µs | 1.62 µs | 0.85× |
| `status`, four property sets | 2.62 µs | 3.98 µs | 1.52× | 2.22 µs | 7.38 µs | 3.32× |
| `status`, one call | 2.62 µs | 1.43 µs | 0.54× | 2.22 µs | 1.95 µs | 0.88× |
| `rows` | 1.74 ms | 3.32 ms | 1.91× | 1.57 ms | 5.10 ms | 3.25× |
| `rows`, read as UTF-8 | 258 µs | 424 µs | | 258 µs | 425 µs | |
| `document` | 2.54 ms | 1.26 ms | 0.49× | 2.54 ms | 1.23 ms | 0.48× |
| `document`, read as UTF-8 | 1.57 ms | 10.64 ms | | 1.58 ms | 10.64 ms | |
| `document`, read as UTF-16 | 2.44 ms | 11.82 ms | | 2.44 ms | 11.82 ms | |
| `blob` | 256 µs | 117 µs | 0.46× | 252 µs | 133 µs | 0.53× |
| `blob`, read | 99 µs | 99 µs | | 99 µs | 99 µs | |

Pixel 9 Pro XL, Android 17, second pass. The three runs' medians are within 7% of each other in every row but the peered megabyte of bytes, which ran from 364 to 422 µs in the default build and from 363 to 400 µs in the NativeAOT build:

| Case | Oahu, default | Peered, default | Peered against Oahu | Oahu, NativeAOT | Peered, NativeAOT | Peered against Oahu |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `noop` | 749 ns | 206 ns | 0.27× | 850 ns | 297 ns | 0.35× |
| `count` | 1.72 µs | 414 ns | 0.24× | 2.06 µs | 561 ns | 0.27× |
| `status`, four property sets | 1.95 µs | 1.15 µs | 0.59× | 2.24 µs | 1.49 µs | 0.66× |
| `status`, one call | 1.95 µs | 816 ns | 0.42× | 2.24 µs | 1.01 µs | 0.45× |
| `rows` | 578 µs | 1.91 ms | 3.30× | 689 µs | 2.51 ms | 3.64× |
| `rows`, read | 56 µs | 57 µs | | 57 µs | 57 µs | |
| `document` | 1.40 ms | 1.61 ms | 1.15× | 1.40 ms | 1.62 ms | 1.16× |
| `document`, read | 1.37 ms | 1.38 ms | | 1.37 ms | 1.41 ms | |
| `blob` | 675 µs | 408 µs | 0.61× | 675 µs | 393 µs | 0.58× |
| `blob`, read | 1.37 ms | 1.40 ms | | 1.36 ms | 1.40 ms | |

The Pixel's split of an Oahu call in the default build. Each cell is the median of three runs, so a row's parts need not add up to its whole:

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| `noop` | 750 ns | 349 ns | 59 ns | | 339 ns |
| `count` | 1.75 µs | 328 ns | 118 ns | 212 ns | 1.10 µs |
| `status` | 1.95 µs | 355 ns | 147 ns | 400 ns | 1.07 µs |
| `rows` | 565 µs | 285 ns | 270 µs | 306 µs | −7 µs (−11 to 5) |
| `document` | 1.44 ms (1.40 to 1.81) | 285 ns | 561 µs | 1.13 ms | −240 µs (−342 to 176) |
| `blob` | 888 µs (871 to 913) | 285 ns | 376 µs | 418 µs | 104 µs (71 to 123) |

What the times say:

- **A call that does little costs more through Oahu, on both phones.** With nothing to do, the Oahu call takes 0.7 to 0.9 µs, against 0.06 to 0.08 µs peered on the iPhone and 0.2 to 0.3 µs on the Pixel. Changing an `int` takes 1.7 to 2.3 µs through Oahu and 0.4 to 1.6 µs peered.
- **1,000 rows are faster through Oahu on both phones**, by 1.9 to 3.3 times on the iPhone and 3.3 to 3.6 times on the Pixel. Peered makes a native row through a peer for each.
- **The record of four values goes either way.** On the iPhone Oahu is ahead of four property sets and behind one call that takes all four. On the Pixel peered is ahead both ways, by 1.5 to 2.4 times.
- **The megabyte of text goes either way.** On the iPhone it arrives in half the time as a peered string and is far slower to read: arriving and one read together, Oahu takes about 4 ms and peered about 12 ms. On the Pixel Oahu is ahead by about 1.15 times, and both give a Java string, so the read costs the same.
- **The megabyte of bytes is faster peered on both phones**, by about 2 times on the iPhone and 1.6 to 1.7 times on the Pixel, which is 0.12 to 0.14 ms a call on the iPhone and 0.27 to 0.28 ms on the Pixel. The read costs the same either way. A message holds the whole value, so Oahu copies it when C# writes it and again when the native reader reads it, where a peer hands over one native array made from the C# one.
- **Bytes cost Oahu far less than text of the same size.** On the iPhone the megabyte of bytes takes a tenth of the time of the megabyte of text, and on the Pixel half. Nothing is validated or converted on the way.
- **On the Pixel, a call that carries little is mostly crossing**: 0.3 µs of the call that does nothing and 1.1 µs of the call that changes an `int` or the record, which is between a little under half and a little over three fifths of each. Kotlin's side of making the call, which allocates a direct buffer for the argument each time, is 0.3 µs more. C# is 7% to 8% of these calls.
- **On the Pixel, the rows divide evenly**: 0.27 µs a row for C# to change and encode it, and 0.31 µs a row for Kotlin to decode and apply it. For the megabyte of text Kotlin's side is 1.1 ms and C#'s 0.56 ms, and for the megabyte of bytes they are 0.42 ms and 0.38 ms.
- **The split of the two megabytes does not add up, and the run does not explain it.** For the text, the two sides timed apart come to 1.69 ms, more than the 1.44 ms of the whole call they are parts of. For the bytes, the split's whole call is 888 µs where the timed case gives 675 µs. Each megabyte allocates a megabyte or more on each side, as the memory figures show, and what that costs may differ from one block to the next. Take the split of these two cases as roughly half to each side and no more.

The Kotlin reader's strings are why the Pixel's figures are what they are. Until `5b3802a0` the reader made a `CharsetDecoder` for each string, and this benchmark's runs of that morning, made without the warm-up before each block, gave 5.5 ms for the rows, 4.2 ms for the megabyte of text and 5.0 µs for the record, with peered ahead in every case.

### Memory

Each figure that is a growth, such as a heap's highest over its start, is worked out within a run, and the table gives the median of the three runs' growths.

Pixel 9 Pro XL, default build. "Highest" is over the block's start. The NativeAOT build allocates and collects much the same, with 44 global references where this one has 45, and its figures are in its summary:

| Case | Transport | Time, a call | C# allocated, a call | C# collections, and their pauses in all | Java allocated, a call | ART collections, and their time in all | Native heap, highest | Java heap, highest | Global references, highest |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `noop` | Oahu | 754 ns | 56 B | 0 | 263 B | 0 | 1 KB | 5.0 MB | 45 |
| `noop` | Peered | 204 ns | 0 B | 0 | 0 B | 0 | 1 KB | 0.03 MB | 45 |
| `count` | Oahu | 1.74 µs | 56 B | 0 | 568 B | 0 | 10 KB | 10.9 MB | 45 |
| `count` | Peered | 442 ns | 0 B | 0 | 15 B | 0 | 1 KB | 0.3 MB | 45 |
| `status` | Oahu | 1.95 µs | 56 B | 0 | 712 B | 0 | 9 KB | 13.6 MB | 45 |
| `status` | Peered, four property sets | 1.18 µs | 0 B | 0 | 64 B | 0 | 0 KB | 1.2 MB | 45 |
| `status` | Peered, one call | 840 ns | 0 B | 0 | 64 B | 0 | 0 KB | 1.2 MB | 45 |
| `rows` | Oahu | 582 µs | 118 KB | 5, 2.8 ms | 180 KB | 0 | 4 KB | 35.2 MB | 45 |
| `rows` | Peered | 1.90 ms | 63 KB | 3, 13.9 ms | 107 KB | 0 | 0.8 MB | 20.8 MB | 45 |
| `rows` | Peered, peers kept | 27.44 ms | 144 KB | 10, all of everything, 1.21 s | 109 KB | 5, 45 ms | 12.2 MB | 4.8 MB | 46,045 |
| `document` | Oahu | 1.34 ms | 1.0 MB | 1, 0.7 ms | 2.0 MB | 0 | 6 KB | 201 MB | 45 |
| `document` | Peered | 1.53 ms | 0 B | 0 | 1.0 MB | 0 | 0 KB | 100 MB | 45 |
| `blob` | Oahu | 1.05 ms | 1.0 MB | 2, 1.4 ms | 1.0 MB | 1, 33 ms | 0 KB | 78 MB | 45 |
| `blob` | Peered | 343 µs | 0 B | 0 | 1.0 MB | 0 | 0 KB | 100 MB | 45 |

iPhone SE (2nd generation). The small cases set off no collection in either build and their footprint did not move, so the table gives `rows`, `document` and `blob`:

| Case | Build | Transport | Time, a call | C# allocated, a call | C# collections, and their pauses in all | Footprint, highest | Footprint after collecting | Collecting after |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `rows` | default | Oahu | 1.87 ms | 118 KB | 5, 2.2 ms | 0.3 MB | 0.2 MB | 1.2 ms |
| `rows` | default | Peered | 3.71 ms | 106 KB | 3, 28.3 ms | 9.9 MB | 8.1 MB | 7.7 ms |
| `rows` | default | Peered, peers kept | 3.51 ms | 228 KB | 3, 27.6 ms | 57.5 MB | 39.1 MB | 30.0 ms |
| `rows` | NativeAOT | Oahu | 1.71 ms | 118 KB | 5, 2.1 ms | 0.2 MB | 0.05 MB | 1.1 ms |
| `rows` | NativeAOT | Peered | 5.54 ms | 403 KB | 19, 44.4 ms | 8.9 MB | 6.1 MB | 10.3 ms |
| `rows` | NativeAOT | Peered, peers kept | 5.83 ms | 552 KB | 21, 128.1 ms | 58.8 MB | 40.2 MB | 25.6 ms |
| `document` | default | Oahu | 2.77 ms | 1.0 MB | 2, 2.1 ms | 66.0 MB | 1.2 MB | 2.0 ms |
| `document` | default | Peered | 1.28 ms | 97 B | 0 | 0 MB | 0 MB | 2.2 ms |
| `document` | NativeAOT | Oahu | 2.76 ms | 1.0 MB | 2, 1.9 ms | 69.0 MB | 1.1 MB | 1.8 ms |
| `document` | NativeAOT | Peered | 1.27 ms | 0 B | 0 | 0 MB | 0 MB | 2.1 ms |
| `blob` | default | Oahu | 454 µs | 1.0 MB | 2, 1.8 ms | 65.5 MB | 0 MB | 1.9 ms |
| `blob` | default | Peered | 270 µs | 899 B | 0 | 0 MB | 0 MB | 2.3 ms |
| `blob` | NativeAOT | Oahu | 454 µs | 1.0 MB | 2, 1.7 ms | 68.5 MB | 0 MB | 1.8 ms |
| `blob` | NativeAOT | Peered | 281 µs | 5.0 KB | 0 | 0 MB | −0.06 MB | 2.8 ms |

A small call on the iPhone allocates 152 B in C# through Oahu and 96 B peered in the default build, and 48 B and nothing in the NativeAOT build.

What the memory figures say:

- **Small calls cost little either way.** In 20,000 calls neither transport set off a collection on either phone. Oahu allocates 48 to 152 B in C# for a call and peered 0 to 96 B. On the Pixel, Oahu's Kotlin side allocates 0.2 to 0.7 KB for a call where peered allocates 0 to 64 B, so the Java heap grew by 4 to 14 MB over a block, against 0.03 to 1.2 MB.
- **Oahu's use of global references does not grow with what it carries.** It held the app's own 45, or 44 in the NativeAOT build, through every case. Peered holds one for each native object C# has a peer of.
- **Peers left to the collectors are the costliest thing measured.** On the Pixel the block reached 46,045 global references. .NET for Android collects everything each time nine tenths of Android's 51,200 are in use, and the log has "46080 outstanding GREFs. Performing a full GC!" for those collections. A call took 27 ms where the same call took 1.9 ms with its peers disposed. On the iPhone there is no such limit and the call took about the same time, and the footprint rose by 57 to 59 MB, 39 to 40 MB of which was still held after a collection.
- **A C# collection pauses for longer with peered rows, though every peer was disposed.** In the default builds each collection paused about 0.4 ms on the iPhone and 0.6 ms on the Pixel with Oahu, and about 9 ms and 5 ms with peered. Oahu collected more often, five times against three, and paused for less in all.
- **For the rows Oahu allocates more than peered and holds less.** It allocates 118 KB in C# against 63 to 106 KB in the default builds, and on the Pixel 180 KB of Java objects against 107 KB. The iPhone's footprint rose by 0.3 MB at most, against 9 to 10 MB peered. In the iPhone's NativeAOT build peered allocates 403 KB in C# and collects 19 times.
- **Every megabyte through Oahu allocates a megabyte in C#, text or bytes.** The exporter keeps a writer for the next message only while its buffer is 1 MB or smaller, and either message is a few bytes over, so each call allocates a new one. In 100 calls that made one or two collections of everything, paused 0.5 to 2.2 ms in all, and on the iPhone a footprint 66 to 69 MB over its start at the highest. How much smaller a value must be to allocate nothing depends on how the writer's buffer grows, which the run did not try. Peered allocates nothing in C# for the text, and under 5 KB for the bytes on the iPhone, where it makes an `NSData` for each call.
- **On the Pixel the megabyte of text is two megabytes of Java objects through Oahu and one peered, and the megabyte of bytes is one either way.** The text made ART collect in no run. Oahu's bytes made it collect once in five of the six runs, for 29 to 39 ms that did not block the app, and the block's calls averaged 1.0 ms with that collection and 0.56 ms in the run without it. Peered bytes allocate as much in Java and made ART collect in none, which the run does not explain.
- **A megabyte's counted block averages more for a call than its timed median on the iPhone**, 454 µs against 256 µs for Oahu's bytes and 270 µs against 117 µs for peered. The counted block is a mean over 100 calls with nothing collected by hand, and the timed blocks are ten calls each with a collection before each. The pauses counted are too short to make up the difference, and what does was not looked for.

### What the figures do not say

- What decides the crossing's time on the Pixel, or how it divides between the way in and the way out. It is a remainder, not a measurement.
- Where an Oahu call's time goes on the iPhone. The split is in the Android run only.
- How either does on another device. Each table is one phone, and three runs of it made within ten minutes.
- How long the collectors pause the app when peers are kept on the Pixel. The pauses .NET counted came to between 1.2 and 1.6 s in the six runs here and between 0.09 and 2.2 s in the six before them, while a call took 27 to 30 ms in all of them. The time is steady and the count of pauses is not.
- What an app that makes fewer peers at a time would see. 1,000 peers a call, 200 times, is chosen to reach Android's limit. An app that makes a few hundred in its life never gets near it.
- Why the default build's first pass is slower for some cases. That the NativeAOT build's passes are level points at compiling on the device, and no run here turned that compiling off with the warm-up in place.
- How bytes of another size do. One megabyte is a few bytes past what the exporter's kept writer holds, so a value somewhat smaller may cost Oahu less in C# than this one does, and the run has one size.
- What bytes cost when the native side wants something other than the whole value in memory, such as a file or a decoded image. Both transports here end with the bytes in an array.
