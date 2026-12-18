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

## What it leaves out

- **Drawing.** The screen reads none of the values, so nothing is laid out or drawn. Both models store into the platform's own observable state (`@Observable` on iOS, Compose snapshot state on Android), so both pay for a change's notification and neither for what a view does with it.
- **Changes that start in C#.** Every change here answers a native call on the main thread. A change from a timer or from another thread is not measured.
- **Bytes.** The megabyte is text because the bytes value is not merged yet. Text is validated and transcoded on the way; bytes would be copied.
- **Memory.** The run counts C# collections during each transport's samples and nothing else. It does not measure the peak, the native heap or how long a peer keeps a native object alive.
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

`summarize.py` writes the summary from a `result.csv`.

## Results

Medians of one call, from the runs in `results`, on commit `125bff94`. "Peered against Oahu" below 1 means peered was faster.

iPhone SE (2nd generation), iOS 27.2.1:

| Case | Oahu, default | Peered, default | Peered against Oahu | Oahu, NativeAOT | Peered, NativeAOT | Peered against Oahu |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `noop` | 910 ns | 83 ns | 0.09× | 754 ns | 54 ns | 0.07× |
| `count` | 2.24 µs | 883 ns | 0.39× | 1.89 µs | 1.63 µs | 0.86× |
| `status`, four property sets | 2.62 µs | 4.05 µs | 1.55× | 2.22 µs | 7.36 µs | 3.32× |
| `status`, one call | 2.62 µs | 1.46 µs | 0.56× | 2.22 µs | 1.94 µs | 0.88× |
| `rows` | 1.77 ms | 3.37 ms | 1.90× | 1.60 ms | 4.99 ms | 3.11× |
| `rows`, read as UTF-8 | 258 µs | 425 µs | | 258 µs | 424 µs | |
| `document` | 2.46 ms | 1.23 ms | 0.50× | 2.52 ms | 1.22 ms | 0.49× |
| `document`, read as UTF-8 | 1.58 ms | 10.66 ms | | 1.59 ms | 10.78 ms | |
| `document`, read as UTF-16 | 2.45 ms | 11.82 ms | | 2.46 ms | 11.94 ms | |

Pixel 9 Pro XL, Android 17, default build, second pass:

| Case | Oahu | Peered | Peered against Oahu |
| --- | ---: | ---: | ---: |
| `noop` | 684 ns | 209 ns | 0.31× |
| `count` | 1.59 µs | 408 ns | 0.26× |
| `status`, four property sets | 6.25 µs | 1.47 µs | 0.24× |
| `status`, one call | 6.25 µs | 1.16 µs | 0.19× |
| `rows` | 5.53 ms | 2.18 ms | 0.39× |
| `rows`, read | 63 µs | 66 µs | |
| `document` | 3.98 ms | 1.68 ms | 0.42× |
| `document`, read | 1.50 ms | 1.59 ms | |

The same run's split of an Oahu call, each part's median and its share of the whole call:

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| `noop` | 1.02 µs | 437 ns (43%) | 57 ns (6%) | | 524 ns (51%) |
| `count` | 1.61 µs | 297 ns (18%) | 116 ns (7%) | 176 ns (11%) | 1.02 µs (63%) |
| `status` | 6.10 µs | 371 ns (6%) | 207 ns (3%) | 4.57 µs (75%) | 952 ns (16%) |
| `rows` | 5.49 ms | 366 ns (0%) | 290 µs (5%) | 5.42 ms (99%) | −219 µs (−4%) |
| `document` | 4.14 ms | 447 ns (0%) | 182 µs (4%) | 4.01 ms (97%) | −51 µs (−1%) |

What the figures say:

- A call through Oahu costs more than a call through a binding when the call does little. With nothing to do, the Oahu call takes about 0.8 µs on the iPhone and 0.7 µs on the Pixel, against 0.05 to 0.08 µs and 0.2 µs.
- On the iPhone Oahu is ahead once C# would otherwise cross several times for one change: four property sets, or a peer for each of 1,000 rows. In the NativeAOT build the 1,000 peers also made the only C# collections of any run, four in 60 samples.
- On the iPhone the megabyte arrives sooner as a peered string and is far slower to read, in either encoding. Arriving and one read together, Oahu takes about 4 ms and peered about 12 ms.
- On the Pixel peered is ahead in every case, by between 2.4 and 5.4 times. Both transports give a Java string, so the read costs the same.
- On the Pixel, C# is the small part of an Oahu call: 3% to 7% of it in every case, and 0.29 µs a row to change and encode 1,000 rows.
- On the Pixel, a value with text in it spends its time in Kotlin's decoding. An `int` takes 0.18 µs to decode and apply, a row with two strings 5.4 µs, and the record with one string 4.6 µs here and 2.8 µs in the run with tiering off. That is 97% to 99% of the call for the rows and the megabyte, and three quarters of it for the record. The run does not time string decoding by itself. `OahuReader.readString` makes a new `CharsetDecoder` for each string, which is the likely reason.
- On the Pixel, a call that carries little is mostly crossing: half of the call that does nothing, and about 1 µs of the 1.6 µs that changes an `int`. Kotlin's side of making the call, which allocates a direct buffer for the argument each time, is 0.3 to 0.4 µs more.
- On the Pixel the first pass is slower than the second by 1.5 to 5 times for the small cases, for both transports, and by 1.1 times for Oahu's rows, which Kotlin's decoding decides. With .NET's tiered compilation off (`results/android/20261217-191158-default-tiering-off`), the `int` and the rows take the same time in both passes, to within 1%, for both transports, and the second pass is slower than with tiering on: 2.58 µs against 1.59 µs for Oahu's `int`. The record did not follow: with tiering off its second pass was the slower one, which the run does not explain.

What they do not say:

- What decides the crossing's time on the Pixel, or how it divides between the way in and the way out. It is a remainder, not a measurement.
- Where an Oahu call's time goes on the iPhone. The split is in the Android run only.
- Anything about NativeAOT on Android. The app builds and ends at its first call from Kotlin, because the type map NativeAOT uses calls the port's connector by a name `AdamE.Oahu.Android` does not give it.
- How either does on another device. Each table is one device, and each column one run. One earlier run of the split, made before the UI thread was kept on one processor and not kept here, gave shares for the record, the rows and the megabyte within six points of these, and a whole call for the `int` that took 2.4 times as long.
