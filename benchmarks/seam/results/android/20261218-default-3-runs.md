## Pixel 9 Pro XL Android 17, 3 runs

- platform: android
- runtime: .NET 11.0.0
- dynamicCodeCompiled: True
- driver: kotlin
- mainThreadCpu: 7 of 3105000 kHz

Each time is the median of the runs' medians, with the lowest and the highest run beside it.

| Case | Transport | A call | Against Oahu | Read |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 749 ns (748 ns to 755 ns) | 1.00× |  |
| noop | peered | 206 ns (205 ns to 206 ns) | 0.27× |  |
| count | oahu | 1.72 µs (1.70 µs to 1.77 µs) | 1.00× |  |
| count | peered | 414 ns (414 ns to 436 ns) | 0.24× |  |
| status | oahu | 1.95 µs (1.92 µs to 1.97 µs) | 1.00× |  |
| status | peered-properties | 1.15 µs (1.13 µs to 1.17 µs) | 0.59× |  |
| status | peered-call | 816 ns (814 ns to 832 ns) | 0.42× |  |
| rows | oahu | 578.37 µs (572.69 µs to 582.46 µs) | 1.00× | 56.48 µs (56.44 µs to 56.48 µs) |
| rows | peered | 1.91 ms (1.90 ms to 1.92 ms) | 3.30× | 57.13 µs (56.82 µs to 57.37 µs) |
| document | oahu | 1.40 ms (1.39 ms to 1.43 ms) | 1.00× | 1.37 ms (1.37 ms to 1.37 ms) |
| document | peered | 1.61 ms (1.59 ms to 1.61 ms) | 1.15× | 1.38 ms (1.38 ms to 1.39 ms) |
| blob | oahu | 674.83 µs (671.51 µs to 688.60 µs) | 1.00× | 1.37 ms (1.37 ms to 1.38 ms) |
| blob | peered | 408.45 µs (364.36 µs to 422.18 µs) | 0.61× | 1.40 ms (1.38 ms to 1.40 ms) |

Where an Oahu call's time goes, the same way.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 750 ns (733 ns to 753 ns) | 349 ns (340 ns to 353 ns) | 59 ns (56 ns to 59 ns) |  | 339 ns (329 ns to 354 ns) |
| count | 1.75 µs (1.68 µs to 1.76 µs) | 328 ns (319 ns to 336 ns) | 118 ns (117 ns to 118 ns) | 212 ns (204 ns to 215 ns) | 1.10 µs (1.02 µs to 1.11 µs) |
| status | 1.95 µs (1.89 µs to 2.01 µs) | 355 ns (336 ns to 366 ns) | 147 ns (144 ns to 149 ns) | 400 ns (398 ns to 404 ns) | 1.07 µs (981 ns to 1.10 µs) |
| rows | 565.08 µs (563.97 µs to 571.17 µs) | 285 ns (285 ns to 285 ns) | 269.77 µs (259.15 µs to 271.32 µs) | 305.91 µs (299.93 µs to 306.66 µs) | -7.10 µs (-10.88 µs to 4.60 µs) |
| document | 1.44 ms (1.40 ms to 1.81 ms) | 285 ns (285 ns to 285 ns) | 561.20 µs (552.57 µs to 562.28 µs) | 1.13 ms (1.08 ms to 1.18 ms) | -239.69 µs (-342.47 µs to 175.50 µs) |
| blob | 888.25 µs (871.34 µs to 913.00 µs) | 285 ns (285 ns to 285 ns) | 376.16 µs (368.37 µs to 399.54 µs) | 417.89 µs (390.62 µs to 421.26 µs) | 104.27 µs (70.54 µs to 123.09 µs) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 754 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.1 KB | 5.0 MB | 20.32 ms |
| noop | peered | 20000 | 204 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 800 B | 32.0 KB | 11.27 ms |
| count | oahu | 20000 | 1.74 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.4 KB | 10.9 MB | 15.07 ms |
| count | peered | 20000 | 442 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 7.98 ms |
| status | oahu | 20000 | 1.95 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.2 KB | 13.6 MB | 33.65 ms |
| status | peered-properties | 20000 | 1.18 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 13.31 ms |
| status | peered-call | 20000 | 840 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 11.43 ms |
| rows | oahu | 200 | 581.83 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.80 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 13.24 ms |
| rows | peered | 200 | 1.90 ms | 62.8 KB | 3 | 13.86 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 34.84 ms |
| rows | peered-kept | 200 | 27.44 ms | 143.6 KB | 10, of which 10 of generation 1 and 10 of 2 | 1209.78 ms | 108.6 KB | 5 | 45 ms | 45, 46045, 1045 | 12.2 MB | 4.8 MB | 61.97 ms |
| document | oahu | 100 | 1.34 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 651.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 63.44 ms |
| document | peered | 100 | 1.53 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 46.63 ms |
| blob | oahu | 100 | 1.05 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.35 ms | 1.0 MB | 1 | 33 ms | 45, 45, 45 | 0 B | 78.4 MB | 32.43 ms |
| blob | peered | 100 | 343.45 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 29.14 ms |

