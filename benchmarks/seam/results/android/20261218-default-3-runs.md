## Pixel 9 Pro XL Android 17, 3 runs

- platform: android
- runtime: .NET 11.0.0
- dynamicCodeCompiled: True
- driver: kotlin
- mainThreadCpu: 7 of 3105000 kHz

Each time is the median of the runs' medians, with the lowest and the highest run beside it.

| Case | Transport | A call | Against Oahu | Read |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 740 ns (704 ns to 787 ns) | 1.00× |  |
| noop | peered | 214 ns (204 ns to 240 ns) | 0.29× |  |
| count | oahu | 1.99 µs (1.69 µs to 2.22 µs) | 1.00× |  |
| count | peered | 484 ns (437 ns to 634 ns) | 0.24× |  |
| status | oahu | 5.03 µs (4.56 µs to 5.19 µs) | 1.00× |  |
| status | peered-properties | 1.17 µs (1.15 µs to 1.19 µs) | 0.23× |  |
| status | peered-call | 829 ns (801 ns to 1.08 µs) | 0.16× |  |
| rows | oahu | 5.51 ms (5.49 ms to 5.86 ms) | 1.00× | 63.25 µs (62.85 µs to 63.84 µs) |
| rows | peered | 2.02 ms (1.89 ms to 2.13 ms) | 0.37× | 60.65 µs (60.63 µs to 65.47 µs) |
| document | oahu | 4.16 ms (3.97 ms to 4.23 ms) | 1.00× | 1.47 ms (1.42 ms to 1.51 ms) |
| document | peered | 1.64 ms (1.53 ms to 1.68 ms) | 0.39× | 1.57 ms (1.39 ms to 1.59 ms) |

Where an Oahu call's time goes, the same way.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 765 ns (765 ns to 950 ns) | 322 ns (318 ns to 382 ns) | 59 ns (55 ns to 78 ns) |  | 393 ns (383 ns to 490 ns) |
| count | 2.66 µs (1.85 µs to 2.67 µs) | 465 ns (321 ns to 514 ns) | 153 ns (140 ns to 238 ns) | 268 ns (196 ns to 332 ns) | 1.58 µs (1.19 µs to 1.78 µs) |
| status | 5.17 µs (4.75 µs to 5.54 µs) | 329 ns (314 ns to 360 ns) | 167 ns (164 ns to 240 ns) | 3.12 µs (3.02 µs to 3.32 µs) | 1.27 µs (1.26 µs to 1.89 µs) |
| rows | 5.64 ms (5.58 ms to 5.73 ms) | 326 ns (285 ns to 326 ns) | 277.14 µs (275.47 µs to 414.39 µs) | 5.28 ms (5.22 ms to 5.45 ms) | 13.31 µs (-152.45 µs to 171.43 µs) |
| document | 4.05 ms (3.96 ms to 4.12 ms) | 427 ns (406 ns to 488 ns) | 177.41 µs (153.69 µs to 193.97 µs) | 4.03 ms (3.97 ms to 4.06 ms) | -157.45 µs (-189.07 µs to -108.42 µs) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 867 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.0 KB | 5.0 MB | 11.38 ms |
| noop | peered | 20000 | 243 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 13.93 ms |
| count | oahu | 20000 | 1.81 µs | 56 B | 0 | 0 ns | 560 B | 0 | 0 ms | 45, 45, 45 | 9.0 KB | 10.7 MB | 15.23 ms |
| count | peered | 20000 | 502 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 15.90 ms |
| status | oahu | 20000 | 4.68 µs | 56 B | 0 | 0 ns | 1.2 KB | 0 | 0 ms | 45, 45, 45 | 8.9 MB | 23.8 MB | 21.39 ms |
| status | peered-properties | 20000 | 1.26 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 15.60 ms |
| status | peered-call | 20000 | 949 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 12.33 ms |
| rows | oahu | 200 | 6.47 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 4.67 ms | 867.7 KB | 0 | 0 ms | 45, 45, 45 | 171.8 MB | 169.5 MB | 78.84 ms |
| rows | peered | 200 | 2.06 ms | 62.8 KB | 3 | 15.43 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.1 KB | 20.8 MB | 41.23 ms |
| rows | peered-kept | 200 | 29.61 ms | 143.5 KB | 9, of which 9 of generation 1 and 9 of 2 | 1287.27 ms | 108.6 KB | 5 | 52 ms | 45, 46045, 1045 | 14.9 MB | 4.8 MB | 195.65 ms |
| document | oahu | 100 | 4.12 ms | 56 B | 0 | 0 ns | 6.7 MB | 5 | 134 ms | 45, 45, 45 | 19.0 KB | 221.8 MB | 30.43 ms |
| document | peered | 100 | 1.65 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 30.82 ms |

