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
| noop | oahu | 704 ns | 795 ns | 717 ns | 1.00× |  | 0 | 200 |
| noop | peered | 214 ns | 216 ns | 217 ns | 0.30× |  | 0 | 200 |
| count | oahu | 1.69 µs | 1.88 µs | 1.70 µs | 1.00× |  | 0 | 200 |
| count | peered | 437 ns | 607 ns | 453 ns | 0.26× |  | 0 | 200 |
| status | oahu | 4.56 µs | 5.04 µs | 4.57 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.15 µs | 1.48 µs | 1.24 µs | 0.25× |  | 0 | 200 |
| status | peered-call | 829 ns | 1.10 µs | 891 ns | 0.18× |  | 0 | 200 |
| rows | oahu | 5.49 ms | 8.23 ms | 5.82 ms | 1.00× | 62.85 µs | 0 | 60 |
| rows | peered | 2.02 ms | 2.43 ms | 2.05 ms | 0.37× | 60.63 µs | 0 | 60 |
| document | oahu | 4.23 ms | 6.06 ms | 4.31 ms | 1.00× | 1.51 ms | 0 | 40 |
| document | peered | 1.64 ms | 1.83 ms | 1.64 ms | 0.39× | 1.59 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 3.35 µs | 704 ns | 4.76× |
| noop | peered | 1.28 µs | 214 ns | 5.97× |
| count | oahu | 5.18 µs | 1.69 µs | 3.07× |
| count | peered | 1.63 µs | 437 ns | 3.73× |
| status | oahu | 7.84 µs | 4.56 µs | 1.72× |
| status | peered-properties | 2.60 µs | 1.15 µs | 2.26× |
| status | peered-call | 1.78 µs | 829 ns | 2.15× |
| rows | oahu | 6.35 ms | 5.49 ms | 1.16× |
| rows | peered | 3.34 ms | 2.02 ms | 1.66× |
| document | oahu | 3.65 ms | 4.23 ms | 0.86× |
| document | peered | 1.48 ms | 1.64 ms | 0.90× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 765 ns | 322 ns (42%) | 59 ns (8%) |  | 383 ns (50%) |
| count | 2.66 µs | 514 ns (19%) | 238 ns (9%) | 332 ns (12%) | 1.58 µs (59%) |
| status | 5.54 µs | 360 ns (7%) | 167 ns (3%) | 3.12 µs (56%) | 1.89 µs (34%) |
| rows | 5.73 ms | 326 ns (0%) | 275.47 µs (5%) | 5.28 ms (92%) | 171.43 µs (3%) |
| document | 4.12 ms | 488 ns (0%) | 193.97 µs (5%) | 4.03 ms (98%) | -108.42 µs (-3%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 756 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.0 KB | 5.0 MB | 10.22 ms |
| noop | peered | 20000 | 243 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 96 B | 32.0 KB | 12.58 ms |
| count | oahu | 20000 | 1.66 µs | 56 B | 0 | 0 ns | 560 B | 0 | 0 ms | 45, 45, 45 | 8.6 KB | 10.7 MB | 11.26 ms |
| count | peered | 20000 | 502 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 18.82 ms |
| status | oahu | 20000 | 4.49 µs | 56 B | 0 | 0 ns | 1.2 KB | 0 | 0 ms | 45, 45, 45 | 8.9 MB | 23.8 MB | 12.06 ms |
| status | peered-properties | 20000 | 1.14 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 592 B | 1.2 MB | 14.88 ms |
| status | peered-call | 20000 | 1.05 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 12.33 ms |
| rows | oahu | 200 | 6.47 ms | 117.7 KB | 5, of which 1 of generation 1 and 0 of 2 | 4.67 ms | 861.3 KB | 0 | 0 ms | 45, 45, 45 | 171.8 MB | 168.3 MB | 78.10 ms |
| rows | peered | 200 | 2.06 ms | 62.8 KB | 3 | 15.43 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.1 KB | 20.8 MB | 41.23 ms |
| rows | peered-kept | 200 | 29.10 ms | 143.6 KB | 11, of which 11 of generation 1 and 11 of 2 | 1287.27 ms | 108.6 KB | 5 | 52 ms | 45, 46045, 1045 | 14.0 MB | 4.8 MB | 195.65 ms |
| document | oahu | 100 | 4.00 ms | 56 B | 0 | 0 ns | 6.7 MB | 5 | 134 ms | 45, 45, 45 | 19.8 KB | 221.8 MB | 30.43 ms |
| document | peered | 100 | 1.79 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 30.82 ms |

