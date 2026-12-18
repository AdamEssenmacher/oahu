# Seam benchmark

Measures what it costs to show a C# view model's values in a native screen two ways, on a device:

- **Oahu.** The contract's generated exporter encodes each change to bytes, the bytes cross once, and the generated Swift or Kotlin model decodes them into native values.
- **Peered.** C# holds a peer of the native model, made by a binding as .NET for iOS and .NET for Android make them, and sets its members. Each call crosses on its own, and each native object C# makes has a peer.

Both are driven by the same native code, hold the same values, and are checked against each other after every case.

## What a sample is

The native driver calls a method and times the call with the device's clock: `model.increment()` on the generated Oahu model, or `handler.increment()` on a C# object the binding exposes to native code. Either way the call enters C#, C# changes the value, and the call returns once the native model holds it. An Oahu call delivers its changes before it returns, and the peered handler has set the native model's members.

| Case | What one call does |
| --- | --- |
| `noop` | Nothing. The call alone. |
| `count` | Changes an `int`. |
| `status` | Changes a record of a string, an `int`, a `bool` and a `double`. Peered does it once with four property sets and once with one call that takes all four. |
| `rows` | Replaces a keyed list's 1,000 rows, each a key, a text and a `bool`. Oahu sends a clear and 1,000 inserts; peered makes 1,000 native rows through peers and sets an array. |
| `document` | Changes a string of 1,048,576 ASCII characters. |

For `rows` and `document` the driver also times a read of every character of what arrived, apart from the call. A string that crosses is not always in the form the platform reads fastest, and the read is where that shows. On iOS the read is timed twice, as UTF-8 and as UTF-16: a string from Oahu is Swift's own, and one from a peer is an `NSString` that Swift bridges as it is read.

Each case runs its transports in turn, in four blocks each. Before a block C# collects, and the block's first samples are not kept. A sample of the three small cases is 100 calls. The summary gives the time of one call.

On Android the run does two more things, which the iOS run has no need of:

- **It runs the cases twice and reports the second pass.** .NET compiles on the device there, and recompiles the code a run uses most while the first pass runs. Until it has, a small call takes two to five times as long. The summary gives the first pass beside the second. The iOS builds compile nothing on the device, and their blocks of samples are level from the first.
- **It keeps the UI thread on the processor with the highest top frequency.** A phone's processors are of several speeds, and a thread that moves between them takes a different time for the same work. Before this, two measurements of the same call in one run differed by more than two times.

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

After the cases are timed, each case's calls run once more to be counted: 20,000 calls of each small case, 200 of `rows` and 100 of `document`, in a block for each transport. A block's calls follow one another with nothing collected by hand between them, as an app makes them. Both sides are collected before a block, and again after it, and that second collection is timed: it is what the block left the collectors to do.

| Figure | Where | What it is |
| --- | --- | --- |
| Time, a call | both | The block's whole time over its calls. Unlike a sample's, it includes every collection the calls set off. |
| C# allocated, collections, paused | both | .NET's own counts: bytes allocated, collections of each generation, and the time collections paused the app. |
| Java allocated, ART collections | Android | ART's own counts, from `Debug.getRuntimeStat`. ART counts allocated bytes a thread's buffer at a time, so a few kilobytes of a block's total are not its own. |
| Global references | Android | The JNI global references .NET holds: before the block, at their highest, and after the collection that follows it. Each peer of a Java object holds one, and Android gives an app 51,200. |
| Native heap, Java heap | Android | Bytes in use, at their highest over the block's start. |
| Footprint | iOS | What iOS holds against the app's memory limit: at its highest over the block's start, and after the collection that follows. |
| Malloc in use | iOS | The bytes of the process's malloc blocks in use, at their highest over the block's start. |

The highest figures are read after every call of `rows` and `document` and every 1,000 calls of the small cases, so a peak inside one call is not seen: the 1,000 global references the peered `rows` holds while it makes its rows are disposed before the call returns.

`rows` has a third block, `peered-kept`, in which the peered handler disposes none of its rows' peers and leaves them to the collectors, as code that does not call `Dispose` does. The native model holds the last rows it was given, and on Android their 1,000 peers are still there after the collection that follows the block.

On iOS each counted call is in an autorelease pool of its own, as a call from an app's event is in the event's. Without one, the loop kept every native row the peered handler had made until the block ended, 25 MB of them, which no app does. The timed cases have no such pool, so on iOS whatever a call autoreleases is released outside its sample.

Before a block the driver keeps the processor busy for a fifth of a second. The collection before a block leaves the processor slowed, and without this the iPhone's small cases took about twice as long counted as timed.

## What it leaves out

- **Drawing.** The screen reads none of the values, so nothing is laid out or drawn. Both models store into the platform's own observable state (`@Observable` on iOS, Compose snapshot state on Android), so both pay for a change's notification and neither for what a view does with it.
- **Changes that start in C#.** Every change here answers a native call on the main thread. A change from a timer or from another thread is not measured.
- **Bytes.** The megabyte is text because the bytes value is not merged yet. Text is validated and transcoded on the way; bytes would be copied.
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

`default` is the SDK's own Release build and `aot` is NativeAOT. Anything after the form goes to the build: `-p:TieredCompilation=false` is how the run in `results` with tiering off was made. A run writes `result.csv`, `host.txt` and `summary.md` to `results/<platform>/<time>-<form>/`, and fails if a check after any case finds the two models holding different values.

`summarize.py` writes the summary from a `result.csv`. With `--across` and several runs of one build it writes one summary of them all: each time is the median of the runs' medians, with the lowest and the highest run beside it.

`run-android.sh` stops with status 3 unless the phone is idle: the app is not running there and the home screen is on top. The phone these results come from is shared, and an install or a launch would spoil another run.

## Results

Three runs of each build on each device, made on 2026-12-18 at commit `6a6edce3`, with the library as it is at `125bff94`. Each figure is the median of the three runs' own medians. The summaries of each build's three runs are in `results/<platform>/`, with the lowest and the highest run beside every time. "Peered against Oahu" below 1 means peered was faster.

### Time

iPhone SE (2nd generation), iOS 27.2.1. The three runs' medians are within 4% of each other in every row:

| Case | Oahu, default | Peered, default | Peered against Oahu | Oahu, NativeAOT | Peered, NativeAOT | Peered against Oahu |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `noop` | 898 ns | 82 ns | 0.09× | 743 ns | 54 ns | 0.07× |
| `count` | 2.20 µs | 874 ns | 0.40× | 1.87 µs | 1.60 µs | 0.86× |
| `status`, four property sets | 2.56 µs | 3.97 µs | 1.55× | 2.20 µs | 7.33 µs | 3.33× |
| `status`, one call | 2.56 µs | 1.45 µs | 0.57× | 2.20 µs | 1.93 µs | 0.88× |
| `rows` | 1.73 ms | 3.28 ms | 1.89× | 1.56 ms | 4.99 ms | 3.20× |
| `rows`, read as UTF-8 | 259 µs | 424 µs | | 258 µs | 424 µs | |
| `document` | 2.46 ms | 1.24 ms | 0.50× | 2.46 ms | 1.25 ms | 0.51× |
| `document`, read as UTF-8 | 1.57 ms | 10.64 ms | | 1.57 ms | 10.64 ms | |
| `document`, read as UTF-16 | 2.44 ms | 11.82 ms | | 2.45 ms | 11.82 ms | |

Pixel 9 Pro XL, Android 17, default build, second pass, with the lowest and the highest run:

| Case | Oahu | Peered | Peered against Oahu |
| --- | ---: | ---: | ---: |
| `noop` | 740 ns (704 to 787) | 214 ns (204 to 240) | 0.29× |
| `count` | 1.99 µs (1.69 to 2.22) | 484 ns (437 to 634) | 0.24× |
| `status`, four property sets | 5.03 µs (4.56 to 5.19) | 1.17 µs (1.15 to 1.19) | 0.23× |
| `status`, one call | 5.03 µs (4.56 to 5.19) | 829 ns (801 to 1,080) | 0.16× |
| `rows` | 5.51 ms (5.49 to 5.86) | 2.02 ms (1.89 to 2.13) | 0.37× |
| `rows`, read | 63 µs | 61 µs | |
| `document` | 4.16 ms (3.97 to 4.23) | 1.64 ms (1.53 to 1.68) | 0.39× |
| `document`, read | 1.47 ms | 1.57 ms | |

The Pixel's split of an Oahu call. Each cell is the median of three runs, so a row's parts need not add up to its whole:

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| `noop` | 765 ns | 322 ns | 59 ns | | 393 ns |
| `count` | 2.66 µs | 465 ns | 153 ns | 268 ns | 1.58 µs |
| `status` | 5.17 µs | 329 ns | 167 ns | 3.12 µs | 1.27 µs |
| `rows` | 5.64 ms | 326 ns | 277 µs | 5.28 ms | 13 µs (−152 to 171) |
| `document` | 4.05 ms | 427 ns | 177 µs | 4.03 ms | −157 µs (−189 to −108) |

What the times say:

- A call through Oahu costs more than a call through a binding when the call does little. With nothing to do, the Oahu call takes 0.7 to 0.9 µs on the iPhone and 0.7 µs on the Pixel, against 0.05 to 0.08 µs and 0.2 µs.
- On the iPhone Oahu is ahead once C# would otherwise cross several times for one change: four property sets, or a peer for each of 1,000 rows.
- On the iPhone the megabyte arrives sooner as a peered string and is far slower to read, in either encoding. Arriving and one read together, Oahu takes about 4 ms and peered about 12 ms.
- On the Pixel peered is ahead in every case, by between 2.5 and 6 times. Both transports give a Java string, so the read costs the same.
- On the Pixel, C# is the small part of an Oahu call: 3% to 8% of it in every case, and 0.28 µs a row to change and encode 1,000 rows.
- On the Pixel, a value with text in it spends its time in Kotlin's decoding. An `int` takes 0.27 µs to decode and apply, a row with two strings 5.3 µs, and the record with one string 3.1 µs. That is more than nine tenths of the call for the rows and the megabyte, and three fifths of it for the record. The run does not time string decoding by itself. `OahuReader.readString` makes a new `CharsetDecoder` for each string, which is the likely reason, and the memory figures below point the same way.
- On the Pixel, a call that carries little is mostly crossing: half of the call that does nothing, and 1.2 to 1.8 µs of the call that changes an `int`. Kotlin's side of making the call, which allocates a direct buffer for the argument each time, is 0.3 to 0.5 µs more.
- On the Pixel the first pass is slower than the second by 1.4 to 6 times for the small cases, for both transports, and by 1.1 to 1.2 times for Oahu's rows, which Kotlin's decoding decides. With .NET's tiered compilation off (`results/android/20261217-191158-default-tiering-off`, one run), the `int` and the rows take the same time in both passes, to within 1%, for both transports, and the second pass is slower than with tiering on: 2.58 µs for Oahu's `int`, against 1.69 to 2.22 µs. The record did not follow: with tiering off its second pass was the slower one, which the run does not explain.

### Memory

Pixel 9 Pro XL, default build. "Highest" is over the block's start:

| Case | Transport | Time, a call | C# allocated, a call | C# collections, and their pauses in all | Java allocated, a call | ART collections, and their time in all | Native heap, highest | Java heap, highest | Global references, highest |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `noop` | Oahu | 867 ns | 56 B | 0 | 263 B | 0 | 1 KB | 5.0 MB | 45 |
| `noop` | Peered | 243 ns | 0 B | 0 | 0 B | 0 | 0 KB | 0.03 MB | 45 |
| `count` | Oahu | 1.81 µs | 56 B | 0 | 560 B | 0 | 9 KB | 10.7 MB | 45 |
| `count` | Peered | 502 ns | 0 B | 0 | 15 B | 0 | 1 KB | 0.3 MB | 45 |
| `status` | Oahu | 4.68 µs | 56 B | 0 | 1.2 KB | 0 | 8.9 MB | 23.8 MB | 45 |
| `status` | Peered, four property sets | 1.26 µs | 0 B | 0 | 64 B | 0 | 1 KB | 1.2 MB | 45 |
| `status` | Peered, one call | 949 ns | 0 B | 0 | 64 B | 0 | 0 KB | 1.2 MB | 45 |
| `rows` | Oahu | 6.47 ms | 118 KB | 5, 4.7 ms | 868 KB | 0 | 172 MB | 170 MB | 45 |
| `rows` | Peered | 2.06 ms | 63 KB | 3, 15.4 ms | 107 KB | 0 | 0.8 MB | 20.8 MB | 45 |
| `rows` | Peered, peers kept | 29.61 ms | 144 KB | 9, all of everything, 1.29 s | 109 KB | 5, 52 ms | 14.9 MB | 4.8 MB | 46,045 |
| `document` | Oahu | 4.12 ms | 56 B | 0 | 6.7 MB | 5, 134 ms | 19 KB | 222 MB | 45 |
| `document` | Peered | 1.65 ms | 0 B | 0 | 1.0 MB | 0 | 0 KB | 100 MB | 45 |

iPhone SE (2nd generation). The small cases and `document` set off no collection in either build, and the footprint did not move by more than 0.3 MB in any of them, so the table gives `rows`:

| Build | Transport | Time, a call | C# allocated, a call | C# collections, and their pauses in all | Footprint, highest | Footprint after collecting | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| default | Oahu | 1.88 ms | 118 KB | 5, 2.2 ms | 0.2 MB | 0.2 MB | 1.2 ms |
| default | Peered | 3.72 ms | 100 KB | 3, 27.3 ms | 9.1 MB | 7.6 MB | 10.9 ms |
| default | Peered, peers kept | 3.61 ms | 241 KB | 4, 44.8 ms | 50.0 MB | 38.4 MB | 32.2 ms |
| NativeAOT | Oahu | 1.70 ms | 118 KB | 5, 2.1 ms | 0 MB | 0 MB | 1.1 ms |
| NativeAOT | Peered | 5.53 ms | 403 KB | 19, 45.1 ms | 9.2 MB | 6.3 MB | 10.3 ms |
| NativeAOT | Peered, peers kept | 5.80 ms | 552 KB | 21, 127.8 ms | 51.2 MB | 40.2 MB | 26.1 ms |

A small call on the iPhone allocates 152 B in C# through Oahu and 96 B peered in the default build, and 48 B and nothing in the NativeAOT build.

What the memory figures say:

- **Small calls cost little either way.** In 20,000 calls neither transport set off a collection on either device. Oahu allocates 48 to 152 B in C# for a call and peered 0 to 96 B. On the Pixel, Oahu's Kotlin side allocates 0.3 to 1.2 KB for a call where peered allocates 0 to 64 B, so the Java heap grew by 5 to 24 MB over a block, against 0.03 to 1.2 MB.
- **Oahu's use of global references does not grow with what it carries.** It held 45 through every case, the app's own. Peered holds one for each native object C# has a peer of.
- **Peers left to the collectors are the costliest thing measured.** On the Pixel the block reached 46,045 global references. .NET for Android collects everything each time nine tenths of Android's 51,200 are in use, and the log has "46080 outstanding GREFs. Performing a full GC!" for each of those collections. A call took 29.6 ms where the same call took 2.06 ms with its peers disposed. On the iPhone there is no such limit and the call took about the same time, and the footprint rose by 50 MB, 38 to 40 MB of which was still held after a collection.
- **A C# collection pauses for longer with peered rows, though every peer was disposed.** In the default builds each collection paused about 0.4 ms on the iPhone and 0.9 ms on the Pixel with Oahu, and about 9 ms and 5 ms with peered. Oahu collected more often, five times against three, and paused for less in all.
- **On the iPhone, Oahu's rows are lighter in every figure but the bytes C# allocates in the default build**, where it allocates 118 KB against 100 KB. In the NativeAOT build peered allocates 403 KB and collects 19 times.
- **On the Pixel, Oahu's Kotlin side is the heaviest allocator in the run.** For the rows it allocates 868 KB of Java objects a call against peered's 107 KB, and for the megabyte 6.7 MB against 1.0 MB, with five ART collections in the 100 calls where peered had none.
- **On the Pixel, each string Oahu decodes also holds native memory until ART collects.** The native heap grew by nothing for the `int`, 464 B a call for the record with its one string, and 880 KB a call for 1,000 rows with two strings each: 450 to 464 B a string, the same in all three runs. ART did not collect during the rows' 200 calls, so the native heap was 172 MB up at their end, and collecting both sides after them took 79 ms, against 41 ms after peered's. The run did not isolate the cause. A `CharsetDecoder` made for each string, each with a native converter, fits it.

### What the figures do not say

- What decides the crossing's time on the Pixel, or how it divides between the way in and the way out. It is a remainder, not a measurement.
- Where an Oahu call's time goes on the iPhone. The split is in the Android run only.
- Anything about NativeAOT on Android. On this branch the app builds and ends at its first call from Kotlin, because the type map NativeAOT uses calls the port's connector by a name `AdamE.Oahu.Android` does not give it.
- How either does on another device. Each table is one device, and three runs of it made within fifteen minutes.
- How long the collectors pause the app when peers are kept on the Pixel. The pauses .NET counted came to 1.22 to 1.31 s in the three runs here and to 0.11 s in a fourth run of the same code that is not kept, while a call took 29 ms in all four. The time is steady and the count of pauses is not.
- What an app that makes fewer peers at a time would see. 1,000 peers a call, 200 times, is chosen to reach Android's limit. An app that makes a few hundred in its life never gets near it.
