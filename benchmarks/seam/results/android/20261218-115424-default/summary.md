## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: True
- driver: kotlin
- processors: 8
- mainThreadCpu: 7 of 3105000 kHz
- checked, both models holding the same values after: noop, count, status, rows, document, memory
- checked in the split: the replayed model holds the rows and the document

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 737 ns | 848 ns | 746 ns | 1.00× |  | 0 | 200 |
| noop | peered | 209 ns | 247 ns | 220 ns | 0.28× |  | 0 | 200 |
| count | oahu | 1.75 µs | 1.88 µs | 1.75 µs | 1.00× |  | 0 | 200 |
| count | peered | 419 ns | 468 ns | 429 ns | 0.24× |  | 0 | 200 |
| status | oahu | 1.95 µs | 2.13 µs | 1.96 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.16 µs | 1.26 µs | 1.17 µs | 0.60× |  | 0 | 200 |
| status | peered-call | 832 ns | 909 ns | 845 ns | 0.43× |  | 0 | 200 |
| rows | oahu | 561.65 µs | 598.02 µs | 560.68 µs | 1.00× | 56.44 µs | 0 | 60 |
| rows | peered | 1.98 ms | 2.03 ms | 1.96 ms | 3.52× | 57.31 µs | 0 | 60 |
| document | oahu | 1.40 ms | 1.86 ms | 1.48 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.58 ms | 1.65 ms | 1.59 ms | 1.13× | 1.38 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.28 µs | 737 ns | 1.74× |
| noop | peered | 313 ns | 209 ns | 1.50× |
| count | oahu | 1.79 µs | 1.75 µs | 1.03× |
| count | peered | 546 ns | 419 ns | 1.30× |
| status | oahu | 2.00 µs | 1.95 µs | 1.03× |
| status | peered-properties | 1.26 µs | 1.16 µs | 1.09× |
| status | peered-call | 857 ns | 832 ns | 1.03× |
| rows | oahu | 964.54 µs | 561.65 µs | 1.72× |
| rows | peered | 2.07 ms | 1.98 ms | 1.05× |
| document | oahu | 1.93 ms | 1.40 ms | 1.38× |
| document | peered | 1.64 ms | 1.58 ms | 1.03× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 745 ns | 346 ns (46%) | 58 ns (8%) |  | 341 ns (46%) |
| count | 1.69 µs | 337 ns (20%) | 118 ns (7%) | 214 ns (13%) | 1.02 µs (60%) |
| status | 1.92 µs | 340 ns (18%) | 142 ns (7%) | 404 ns (21%) | 1.04 µs (54%) |
| rows | 554.42 µs | 285 ns (0%) | 259.09 µs (47%) | 306.01 µs (55%) | -10.97 µs (-2%) |
| document | 1.47 ms | 285 ns (0%) | 553.06 µs (38%) | 1.11 ms (76%) | -194.89 µs (-13%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 694 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 720 B | 5.0 MB | 14.86 ms |
| noop | peered | 20000 | 200 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 13.20 ms |
| count | oahu | 20000 | 1.60 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.0 KB | 10.9 MB | 12.55 ms |
| count | peered | 20000 | 420 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 10.26 ms |
| status | oahu | 20000 | 1.93 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.3 KB | 13.6 MB | 8.69 ms |
| status | peered-properties | 20000 | 1.19 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 13.86 ms |
| status | peered-call | 20000 | 829 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 15.68 ms |
| rows | oahu | 200 | 547.74 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.89 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 16.29 ms |
| rows | peered | 200 | 1.91 ms | 62.8 KB | 3 | 13.82 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 10.14 ms |
| rows | peered-kept | 200 | 27.26 ms | 143.5 KB | 8, of which 8 of generation 1 and 8 of 2 | 1149.43 ms | 108.6 KB | 5 | 82 ms | 45, 46045, 1045 | 12.2 MB | 4.8 MB | 171.84 ms |
| document | oahu | 100 | 1.33 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 681.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 22.20 ms |
| document | peered | 100 | 1.50 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 33.05 ms |

