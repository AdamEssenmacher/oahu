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

`default` is the SDK's own Release build and `aot` is NativeAOT. A run writes `result.csv`, `host.txt` and `summary.md` to `results/<platform>/<time>-<form>/`, and fails if a check after any case finds the two models holding different values.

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

Pixel 9 Pro XL, Android 17, default build:

| Case | Oahu | Peered | Peered against Oahu |
| --- | ---: | ---: | ---: |
| `noop` | 3.74 µs | 1.25 µs | 0.33× |
| `count` | 5.27 µs | 1.41 µs | 0.27× |
| `status`, four property sets | 8.09 µs | 2.95 µs | 0.36× |
| `status`, one call | 8.09 µs | 2.28 µs | 0.28× |
| `rows` | 6.24 ms | 3.49 ms | 0.56× |
| `rows`, read | 64 µs | 59 µs | |
| `document` | 4.13 ms | 1.63 ms | 0.40× |
| `document`, read | 1.50 ms | 1.46 ms | |

What the figures say:

- A call through Oahu costs more than a call through a binding when the call does little. With nothing to do, the Oahu call takes about 0.8 µs on the iPhone and 3.7 µs on the Pixel, against 0.05 to 0.08 µs and 1.25 µs.
- On the iPhone Oahu is ahead once C# would otherwise cross several times for one change: four property sets, or a peer for each of 1,000 rows. In the NativeAOT build the 1,000 peers also made the only C# collections of any run, four in 60 samples.
- On the iPhone the megabyte arrives sooner as a peered string and is far slower to read, in either encoding. Arriving and one read together, Oahu takes about 4 ms and peered about 12 ms.
- On the Pixel peered is ahead in every case, by between 1.8 and 3.7 times. Both transports give a Java string, so the read costs the same.

What they do not say:

- Where Oahu's time goes on the Pixel. The run times a whole call and does not split encoding in C#, the crossing and decoding in Kotlin.
- Anything about NativeAOT on Android. The app builds and ends at its first call from Kotlin, because the type map NativeAOT uses calls the port's connector by a name `AdamE.Oahu.Android` does not give it.
- How either does on another device. Each table is one device, and each column one run.
