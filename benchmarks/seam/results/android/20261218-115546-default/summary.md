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
| noop | oahu | 732 ns | 822 ns | 735 ns | 1.00× |  | 0 | 200 |
| noop | peered | 212 ns | 250 ns | 222 ns | 0.29× |  | 0 | 200 |
| count | oahu | 1.74 µs | 1.90 µs | 1.74 µs | 1.00× |  | 0 | 200 |
| count | peered | 434 ns | 534 ns | 455 ns | 0.25× |  | 0 | 200 |
| status | oahu | 2.01 µs | 2.20 µs | 2.03 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.17 µs | 1.26 µs | 1.18 µs | 0.58× |  | 0 | 200 |
| status | peered-call | 834 ns | 917 ns | 848 ns | 0.41× |  | 0 | 200 |
| rows | oahu | 579.98 µs | 603.11 µs | 576.62 µs | 1.00× | 56.44 µs | 0 | 60 |
| rows | peered | 1.95 ms | 2.04 ms | 1.94 ms | 3.36× | 57.35 µs | 0 | 60 |
| document | oahu | 1.42 ms | 1.86 ms | 1.55 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.61 ms | 1.67 ms | 1.61 ms | 1.14× | 1.40 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.26 µs | 732 ns | 1.72× |
| noop | peered | 310 ns | 212 ns | 1.46× |
| count | oahu | 1.74 µs | 1.74 µs | 1.00× |
| count | peered | 565 ns | 434 ns | 1.30× |
| status | oahu | 2.01 µs | 2.01 µs | 1.00× |
| status | peered-properties | 1.27 µs | 1.17 µs | 1.09× |
| status | peered-call | 836 ns | 834 ns | 1.00× |
| rows | oahu | 980.73 µs | 579.98 µs | 1.69× |
| rows | peered | 2.08 ms | 1.95 ms | 1.07× |
| document | oahu | 1.87 ms | 1.42 ms | 1.32× |
| document | peered | 1.63 ms | 1.61 ms | 1.01× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 727 ns | 336 ns (46%) | 59 ns (8%) |  | 331 ns (46%) |
| count | 1.72 µs | 330 ns (19%) | 120 ns (7%) | 213 ns (12%) | 1.06 µs (62%) |
| status | 1.92 µs | 333 ns (17%) | 149 ns (8%) | 399 ns (21%) | 1.04 µs (54%) |
| rows | 568.12 µs | 285 ns (0%) | 271.46 µs (48%) | 304.99 µs (54%) | -8.63 µs (-2%) |
| document | 1.79 ms | 285 ns (0%) | 551.31 µs (31%) | 1.05 ms (59%) | 188.58 µs (11%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 688 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 720 B | 5.0 MB | 16.87 ms |
| noop | peered | 20000 | 205 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 11.69 ms |
| count | oahu | 20000 | 1.67 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.0 KB | 10.9 MB | 15.40 ms |
| count | peered | 20000 | 422 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 12.99 ms |
| status | oahu | 20000 | 1.86 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.2 KB | 13.6 MB | 26.79 ms |
| status | peered-properties | 20000 | 1.14 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 13.46 ms |
| status | peered-call | 20000 | 792 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 11.80 ms |
| rows | oahu | 200 | 556.55 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.84 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 16.49 ms |
| rows | peered | 200 | 1.90 ms | 62.8 KB | 3 | 13.79 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 8.82 ms |
| rows | peered-kept | 200 | 27.60 ms | 143.5 KB | 7, of which 7 of generation 1 and 7 of 2 | 103.44 ms | 108.2 KB | 4 | 54 ms | 45, 46045, 1045 | 13.4 MB | 4.8 MB | 204.11 ms |
| document | oahu | 100 | 1.32 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 668.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 44.15 ms |
| document | peered | 100 | 1.63 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 15.21 ms |

