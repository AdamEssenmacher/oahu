## Pixel 9 Pro XL Android 17, 3 runs

- platform: android
- runtime: .NET 11.0.0
- dynamicCodeCompiled: True
- driver: kotlin
- mainThreadCpu: 7 of 3105000 kHz

Each time is the median of the runs' medians, with the lowest and the highest run beside it.

| Case | Transport | A call | Against Oahu | Read |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 737 ns (732 ns to 754 ns) | 1.00× |  |
| noop | peered | 209 ns (208 ns to 212 ns) | 0.28× |  |
| count | oahu | 1.74 µs (1.68 µs to 1.75 µs) | 1.00× |  |
| count | peered | 431 ns (419 ns to 434 ns) | 0.25× |  |
| status | oahu | 1.96 µs (1.95 µs to 2.01 µs) | 1.00× |  |
| status | peered-properties | 1.17 µs (1.16 µs to 1.19 µs) | 0.60× |  |
| status | peered-call | 834 ns (832 ns to 844 ns) | 0.43× |  |
| rows | oahu | 573.30 µs (561.65 µs to 579.98 µs) | 1.00× | 56.44 µs (56.44 µs to 56.44 µs) |
| rows | peered | 1.95 ms (1.93 ms to 1.98 ms) | 3.40× | 57.31 µs (57.11 µs to 57.35 µs) |
| document | oahu | 1.40 ms (1.40 ms to 1.42 ms) | 1.00× | 1.37 ms (1.36 ms to 1.37 ms) |
| document | peered | 1.59 ms (1.58 ms to 1.61 ms) | 1.13× | 1.39 ms (1.38 ms to 1.40 ms) |

Where an Oahu call's time goes, the same way.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 745 ns (727 ns to 755 ns) | 346 ns (336 ns to 358 ns) | 58 ns (57 ns to 59 ns) |  | 339 ns (331 ns to 341 ns) |
| count | 1.69 µs (1.69 µs to 1.72 µs) | 330 ns (326 ns to 337 ns) | 120 ns (118 ns to 120 ns) | 213 ns (210 ns to 214 ns) | 1.04 µs (1.02 µs to 1.06 µs) |
| status | 1.92 µs (1.92 µs to 1.96 µs) | 333 ns (332 ns to 340 ns) | 149 ns (142 ns to 150 ns) | 403 ns (399 ns to 404 ns) | 1.04 µs (1.04 µs to 1.08 µs) |
| rows | 554.42 µs (553.63 µs to 568.12 µs) | 285 ns (285 ns to 285 ns) | 271.46 µs (259.09 µs to 275.05 µs) | 304.99 µs (297.93 µs to 306.01 µs) | -10.97 µs (-19.63 µs to -8.63 µs) |
| document | 1.71 ms (1.47 ms to 1.79 ms) | 285 ns (285 ns to 285 ns) | 551.31 µs (544.19 µs to 553.06 µs) | 1.11 ms (1.05 ms to 1.12 ms) | 40.71 µs (-194.89 µs to 188.58 µs) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 694 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 720 B | 5.0 MB | 16.87 ms |
| noop | peered | 20000 | 200 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 11.69 ms |
| count | oahu | 20000 | 1.67 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.0 KB | 10.9 MB | 14.05 ms |
| count | peered | 20000 | 422 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 10.26 ms |
| status | oahu | 20000 | 1.93 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.2 KB | 13.6 MB | 18.72 ms |
| status | peered-properties | 20000 | 1.14 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 13.46 ms |
| status | peered-call | 20000 | 796 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 12.17 ms |
| rows | oahu | 200 | 556.55 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.89 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 16.29 ms |
| rows | peered | 200 | 1.91 ms | 62.8 KB | 3 | 13.82 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 10.14 ms |
| rows | peered-kept | 200 | 27.26 ms | 143.5 KB | 8, of which 8 of generation 1 and 8 of 2 | 1149.43 ms | 108.6 KB | 5 | 54 ms | 45, 46045, 1045 | 12.2 MB | 4.8 MB | 171.84 ms |
| document | oahu | 100 | 1.33 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 681.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 44.15 ms |
| document | peered | 100 | 1.54 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 28.25 ms |

