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
| noop | oahu | 787 ns | 1.15 µs | 851 ns | 1.00× |  | 0 | 200 |
| noop | peered | 240 ns | 259 ns | 241 ns | 0.30× |  | 0 | 200 |
| count | oahu | 1.99 µs | 2.25 µs | 1.95 µs | 1.00× |  | 0 | 200 |
| count | peered | 484 ns | 691 ns | 516 ns | 0.24× |  | 0 | 200 |
| status | oahu | 5.19 µs | 7.05 µs | 5.46 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.19 µs | 1.57 µs | 1.31 µs | 0.23× |  | 0 | 200 |
| status | peered-call | 1.08 µs | 1.22 µs | 1.01 µs | 0.21× |  | 0 | 200 |
| rows | oahu | 5.86 ms | 6.74 ms | 5.97 ms | 1.00× | 63.25 µs | 0 | 60 |
| rows | peered | 2.13 ms | 2.46 ms | 2.17 ms | 0.36× | 65.47 µs | 0 | 60 |
| document | oahu | 4.16 ms | 5.33 ms | 4.22 ms | 1.00× | 1.47 ms | 0 | 40 |
| document | peered | 1.68 ms | 1.87 ms | 1.66 ms | 0.40× | 1.57 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 2.39 µs | 787 ns | 3.03× |
| noop | peered | 905 ns | 240 ns | 3.78× |
| count | oahu | 3.28 µs | 1.99 µs | 1.65× |
| count | peered | 965 ns | 484 ns | 1.99× |
| status | oahu | 7.37 µs | 5.19 µs | 1.42× |
| status | peered-properties | 2.87 µs | 1.19 µs | 2.41× |
| status | peered-call | 1.93 µs | 1.08 µs | 1.79× |
| rows | oahu | 6.30 ms | 5.86 ms | 1.08× |
| rows | peered | 5.18 ms | 2.13 ms | 2.43× |
| document | oahu | 3.84 ms | 4.16 ms | 0.92× |
| document | peered | 1.50 ms | 1.68 ms | 0.89× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 765 ns | 318 ns (41%) | 55 ns (7%) |  | 393 ns (51%) |
| count | 1.85 µs | 321 ns (17%) | 140 ns (8%) | 196 ns (11%) | 1.19 µs (64%) |
| status | 5.17 µs | 329 ns (6%) | 240 ns (5%) | 3.32 µs (64%) | 1.27 µs (25%) |
| rows | 5.64 ms | 326 ns (0%) | 414.39 µs (7%) | 5.22 ms (92%) | 13.31 µs (0%) |
| document | 4.05 ms | 406 ns (0%) | 153.69 µs (4%) | 4.06 ms (100%) | -157.45 µs (-4%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 922 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.7 KB | 5.0 MB | 11.38 ms |
| noop | peered | 20000 | 368 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 10.7 KB | 32.0 KB | 22.75 ms |
| count | oahu | 20000 | 2.05 µs | 56 B | 0 | 0 ns | 560 B | 0 | 0 ms | 45, 45, 45 | 43.4 KB | 10.7 MB | 15.23 ms |
| count | peered | 20000 | 572 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 14.07 ms |
| status | oahu | 20000 | 4.92 µs | 56 B | 0 | 0 ns | 1.2 KB | 0 | 0 ms | 45, 45, 45 | 8.9 MB | 23.8 MB | 22.53 ms |
| status | peered-properties | 20000 | 1.40 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 22.45 ms |
| status | peered-call | 20000 | 845 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 15.25 ms |
| rows | oahu | 200 | 6.46 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 4.74 ms | 867.7 KB | 0 | 0 ms | 45, 45, 45 | 172.6 MB | 169.5 MB | 78.84 ms |
| rows | peered | 200 | 2.09 ms | 62.8 KB | 3 | 15.60 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 329.3 KB | 20.8 MB | 47.69 ms |
| rows | peered-kept | 200 | 29.61 ms | 143.5 KB | 9, of which 9 of generation 1 and 9 of 2 | 1310.80 ms | 108.6 KB | 5 | 46 ms | 45, 46045, 1045 | 11.3 MB | 4.8 MB | 195.65 ms |
| document | oahu | 100 | 4.12 ms | 56 B | 0 | 0 ns | 6.7 MB | 2, 2 blocking | 111 ms | 45, 45, 45 | 40.6 KB | 247.2 MB | 18.29 ms |
| document | peered | 100 | 1.65 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 37.07 ms |

