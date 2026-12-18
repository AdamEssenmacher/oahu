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
| noop | oahu | 754 ns | 934 ns | 763 ns | 1.00× |  | 0 | 200 |
| noop | peered | 208 ns | 256 ns | 222 ns | 0.28× |  | 0 | 200 |
| count | oahu | 1.68 µs | 1.84 µs | 1.68 µs | 1.00× |  | 0 | 200 |
| count | peered | 431 ns | 500 ns | 448 ns | 0.26× |  | 0 | 200 |
| status | oahu | 1.96 µs | 2.15 µs | 1.96 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.19 µs | 1.27 µs | 1.20 µs | 0.61× |  | 0 | 200 |
| status | peered-call | 844 ns | 910 ns | 849 ns | 0.43× |  | 0 | 200 |
| rows | oahu | 573.30 µs | 602.34 µs | 572.35 µs | 1.00× | 56.44 µs | 0 | 60 |
| rows | peered | 1.93 ms | 2.03 ms | 1.93 ms | 3.36× | 57.11 µs | 0 | 60 |
| document | oahu | 1.40 ms | 1.91 ms | 1.49 ms | 1.00× | 1.36 ms | 0 | 40 |
| document | peered | 1.59 ms | 1.64 ms | 1.59 ms | 1.13× | 1.39 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.28 µs | 754 ns | 1.70× |
| noop | peered | 377 ns | 208 ns | 1.81× |
| count | oahu | 1.78 µs | 1.68 µs | 1.06× |
| count | peered | 538 ns | 431 ns | 1.25× |
| status | oahu | 2.01 µs | 1.96 µs | 1.03× |
| status | peered-properties | 1.25 µs | 1.19 µs | 1.04× |
| status | peered-call | 852 ns | 844 ns | 1.01× |
| rows | oahu | 951.97 µs | 573.30 µs | 1.66× |
| rows | peered | 2.09 ms | 1.93 ms | 1.09× |
| document | oahu | 1.90 ms | 1.40 ms | 1.36× |
| document | peered | 1.61 ms | 1.59 ms | 1.01× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 755 ns | 358 ns (47%) | 57 ns (8%) |  | 339 ns (45%) |
| count | 1.69 µs | 326 ns (19%) | 120 ns (7%) | 210 ns (12%) | 1.04 µs (61%) |
| status | 1.96 µs | 332 ns (17%) | 150 ns (8%) | 403 ns (21%) | 1.08 µs (55%) |
| rows | 553.63 µs | 285 ns (0%) | 275.05 µs (50%) | 297.93 µs (54%) | -19.63 µs (-4%) |
| document | 1.71 ms | 285 ns (0%) | 544.19 µs (32%) | 1.12 ms (66%) | 40.71 µs (2%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 707 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 720 B | 5.0 MB | 21.43 ms |
| noop | peered | 20000 | 200 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 11.21 ms |
| count | oahu | 20000 | 1.71 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.3 KB | 10.9 MB | 14.05 ms |
| count | peered | 20000 | 442 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 9.53 ms |
| status | oahu | 20000 | 1.98 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.1 KB | 13.6 MB | 18.72 ms |
| status | peered-properties | 20000 | 1.13 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 11.47 ms |
| status | peered-call | 20000 | 796 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 12.17 ms |
| rows | oahu | 200 | 569.48 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.06 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 16.11 ms |
| rows | peered | 200 | 1.91 ms | 62.8 KB | 3 | 14.12 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 10.75 ms |
| rows | peered-kept | 200 | 27.13 ms | 143.6 KB | 10, of which 10 of generation 1 and 10 of 2 | 2197.19 ms | 109.0 KB | 6 | 45 ms | 45, 46045, 1045 | 12.2 MB | 4.8 MB | 14.80 ms |
| document | oahu | 100 | 1.35 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 2.40 ms | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 44.79 ms |
| document | peered | 100 | 1.54 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 28.25 ms |

