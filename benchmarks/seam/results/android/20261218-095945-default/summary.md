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
| noop | oahu | 740 ns | 939 ns | 754 ns | 1.00× |  | 0 | 200 |
| noop | peered | 204 ns | 329 ns | 234 ns | 0.28× |  | 0 | 200 |
| count | oahu | 2.22 µs | 3.00 µs | 2.18 µs | 1.00× |  | 0 | 200 |
| count | peered | 634 ns | 790 ns | 601 ns | 0.28× |  | 0 | 200 |
| status | oahu | 5.03 µs | 6.99 µs | 5.23 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.17 µs | 2.02 µs | 1.37 µs | 0.23× |  | 0 | 200 |
| status | peered-call | 801 ns | 981 ns | 826 ns | 0.16× |  | 0 | 200 |
| rows | oahu | 5.51 ms | 6.83 ms | 5.74 ms | 1.00× | 63.84 µs | 0 | 60 |
| rows | peered | 1.89 ms | 2.16 ms | 1.94 ms | 0.34× | 60.65 µs | 0 | 60 |
| document | oahu | 3.97 ms | 4.99 ms | 4.14 ms | 1.00× | 1.42 ms | 0 | 40 |
| document | peered | 1.53 ms | 1.68 ms | 1.52 ms | 0.38× | 1.39 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.67 µs | 740 ns | 2.26× |
| noop | peered | 1.07 µs | 204 ns | 5.26× |
| count | oahu | 3.86 µs | 2.22 µs | 1.73× |
| count | peered | 1.16 µs | 634 ns | 1.83× |
| status | oahu | 7.38 µs | 5.03 µs | 1.47× |
| status | peered-properties | 2.78 µs | 1.17 µs | 2.37× |
| status | peered-call | 2.18 µs | 801 ns | 2.73× |
| rows | oahu | 6.41 ms | 5.51 ms | 1.16× |
| rows | peered | 3.61 ms | 1.89 ms | 1.91× |
| document | oahu | 3.67 ms | 3.97 ms | 0.93× |
| document | peered | 1.56 ms | 1.53 ms | 1.02× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 950 ns | 382 ns (40%) | 78 ns (8%) |  | 490 ns (52%) |
| count | 2.67 µs | 465 ns (17%) | 153 ns (6%) | 268 ns (10%) | 1.78 µs (67%) |
| status | 4.75 µs | 314 ns (7%) | 164 ns (3%) | 3.02 µs (64%) | 1.26 µs (26%) |
| rows | 5.58 ms | 285 ns (0%) | 277.14 µs (5%) | 5.45 ms (98%) | -152.45 µs (-3%) |
| document | 3.96 ms | 427 ns (0%) | 177.41 µs (4%) | 3.97 ms (100%) | -189.07 µs (-5%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 867 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.0 KB | 5.0 MB | 15.71 ms |
| noop | peered | 20000 | 201 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 13.93 ms |
| count | oahu | 20000 | 1.81 µs | 56 B | 0 | 0 ns | 560 B | 0 | 0 ms | 45, 45, 45 | 9.0 KB | 10.7 MB | 22.92 ms |
| count | peered | 20000 | 426 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 15.90 ms |
| status | oahu | 20000 | 4.68 µs | 56 B | 0 | 0 ns | 1.2 KB | 0 | 0 ms | 45, 45, 45 | 8.9 MB | 23.8 MB | 21.39 ms |
| status | peered-properties | 20000 | 1.26 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 15.60 ms |
| status | peered-call | 20000 | 949 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 11.32 ms |
| rows | oahu | 200 | 6.60 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 4.59 ms | 946.9 KB | 0 | 0 ms | 45, 45, 45 | 171.8 MB | 185.0 MB | 83.50 ms |
| rows | peered | 200 | 2.05 ms | 62.8 KB | 3 | 15.11 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.1 KB | 20.8 MB | 40.60 ms |
| rows | peered-kept | 200 | 30.49 ms | 143.5 KB | 9, of which 9 of generation 1 and 9 of 2 | 1223.91 ms | 108.6 KB | 5 | 54 ms | 45, 46045, 1045 | 14.9 MB | 4.8 MB | 51.36 ms |
| document | oahu | 100 | 4.25 ms | 56 B | 0 | 0 ns | 6.7 MB | 5 | 142 ms | 45, 45, 45 | 19.0 KB | 205.1 MB | 37.73 ms |
| document | peered | 100 | 1.63 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 28.18 ms |

