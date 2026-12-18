## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: True
- driver: kotlin
- processors: 8
- mainThreadCpu: 7 of 3105000 kHz
- checked, both models holding the same values after: noop, count, status, rows, document, blob, memory
- checked before the record was timed: each transport made both changes
- checked in the split: the replayed model holds the rows; the document and the blob

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 755 ns | 824 ns | 757 ns | 1.00× |  | 0 | 200 |
| noop | peered | 206 ns | 214 ns | 207 ns | 0.27× |  | 0 | 200 |
| count | oahu | 1.77 µs | 1.96 µs | 1.78 µs | 1.00× |  | 0 | 200 |
| count | peered | 436 ns | 515 ns | 455 ns | 0.25× |  | 0 | 200 |
| status | oahu | 1.97 µs | 2.17 µs | 1.99 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.17 µs | 1.24 µs | 1.17 µs | 0.59× |  | 0 | 200 |
| status | peered-call | 816 ns | 896 ns | 826 ns | 0.41× |  | 0 | 200 |
| rows | oahu | 578.37 µs | 606.98 µs | 577.41 µs | 1.00× | 56.44 µs | 0 | 60 |
| rows | peered | 1.92 ms | 2.04 ms | 1.93 ms | 3.32× | 57.37 µs | 0 | 60 |
| document | oahu | 1.43 ms | 1.90 ms | 1.53 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.61 ms | 1.66 ms | 1.60 ms | 1.13× | 1.38 ms | 0 | 40 |
| blob | oahu | 674.83 µs | 918.05 µs | 746.43 µs | 1.00× | 1.38 ms | 0 | 40 |
| blob | peered | 422.18 µs | 479.00 µs | 401.38 µs | 0.63× | 1.40 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.29 µs | 755 ns | 1.71× |
| noop | peered | 309 ns | 206 ns | 1.50× |
| count | oahu | 1.84 µs | 1.77 µs | 1.04× |
| count | peered | 579 ns | 436 ns | 1.33× |
| status | oahu | 2.08 µs | 1.97 µs | 1.06× |
| status | peered-properties | 1.28 µs | 1.17 µs | 1.09× |
| status | peered-call | 859 ns | 816 ns | 1.05× |
| rows | oahu | 951.52 µs | 578.37 µs | 1.65× |
| rows | peered | 2.02 ms | 1.92 ms | 1.05× |
| document | oahu | 1.93 ms | 1.43 ms | 1.35× |
| document | peered | 1.61 ms | 1.61 ms | 1.00× |
| blob | oahu | 682.45 µs | 674.83 µs | 1.01× |
| blob | peered | 392.60 µs | 422.18 µs | 0.93× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 750 ns | 353 ns (47%) | 59 ns (8%) |  | 339 ns (45%) |
| count | 1.75 µs | 336 ns (19%) | 117 ns (7%) | 204 ns (12%) | 1.10 µs (63%) |
| status | 2.01 µs | 366 ns (18%) | 147 ns (7%) | 398 ns (20%) | 1.10 µs (55%) |
| rows | 565.08 µs | 285 ns (0%) | 269.77 µs (48%) | 305.91 µs (54%) | -10.88 µs (-2%) |
| document | 1.81 ms | 285 ns (0%) | 562.28 µs (31%) | 1.08 ms (59%) | 175.50 µs (10%) |
| blob | 913.00 µs | 285 ns (0%) | 368.37 µs (40%) | 421.26 µs (46%) | 123.09 µs (13%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 754 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.1 KB | 5.0 MB | 35.33 ms |
| noop | peered | 20000 | 204 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 800 B | 32.0 KB | 11.27 ms |
| count | oahu | 20000 | 1.75 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 12.5 KB | 10.9 MB | 13.59 ms |
| count | peered | 20000 | 453 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 7.98 ms |
| status | oahu | 20000 | 2.01 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.2 KB | 13.6 MB | 36.15 ms |
| status | peered-properties | 20000 | 1.18 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 12.35 ms |
| status | peered-call | 20000 | 836 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 11.43 ms |
| rows | oahu | 200 | 568.16 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.58 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 15.40 ms |
| rows | peered | 200 | 1.89 ms | 62.8 KB | 3 | 13.86 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 47.74 ms |
| rows | peered-kept | 200 | 27.44 ms | 143.6 KB | 8, of which 8 of generation 1 and 8 of 2 | 1209.78 ms | 108.5 KB | 5 | 45 ms | 45, 46045, 1045 | 12.1 MB | 4.8 MB | 14.42 ms |
| document | oahu | 100 | 1.34 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 655.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.6 KB | 200.8 MB | 80.33 ms |
| document | peered | 100 | 1.52 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 44.54 ms |
| blob | oahu | 100 | 561.34 µs | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 617.00 µs | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.5 MB | 36.89 ms |
| blob | peered | 100 | 342.08 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 29.14 ms |

