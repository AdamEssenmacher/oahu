## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: False
- dynamicCodeCompiled: False
- driver: kotlin
- processors: 8
- mainThreadCpu: 7 of 3105000 kHz
- checked, both models holding the same values after: noop, count, status, rows, document, memory
- checked in the split: the replayed model holds the rows and the document

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 865 ns | 962 ns | 869 ns | 1.00× |  | 0 | 200 |
| noop | peered | 297 ns | 336 ns | 306 ns | 0.34× |  | 0 | 200 |
| count | oahu | 1.94 µs | 2.14 µs | 1.96 µs | 1.00× |  | 0 | 200 |
| count | peered | 557 ns | 602 ns | 566 ns | 0.29× |  | 0 | 200 |
| status | oahu | 2.14 µs | 2.36 µs | 2.18 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.45 µs | 1.56 µs | 1.47 µs | 0.68× |  | 0 | 200 |
| status | peered-call | 1.02 µs | 1.14 µs | 1.04 µs | 0.48× |  | 0 | 200 |
| rows | oahu | 653.30 µs | 689.37 µs | 652.58 µs | 1.00× | 56.48 µs | 0 | 60 |
| rows | peered | 2.40 ms | 2.54 ms | 2.42 ms | 3.67× | 57.19 µs | 0 | 60 |
| document | oahu | 1.25 ms | 1.67 ms | 1.32 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.57 ms | 1.62 ms | 1.56 ms | 1.26× | 1.40 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 875 ns | 865 ns | 1.01× |
| noop | peered | 297 ns | 297 ns | 1.00× |
| count | oahu | 2.10 µs | 1.94 µs | 1.08× |
| count | peered | 553 ns | 557 ns | 0.99× |
| status | oahu | 2.24 µs | 2.14 µs | 1.05× |
| status | peered-properties | 1.45 µs | 1.45 µs | 1.00× |
| status | peered-call | 1.06 µs | 1.02 µs | 1.04× |
| rows | oahu | 650.78 µs | 653.30 µs | 1.00× |
| rows | peered | 2.62 ms | 2.40 ms | 1.09× |
| document | oahu | 1.39 ms | 1.25 ms | 1.12× |
| document | peered | 1.62 ms | 1.57 ms | 1.03× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 855 ns | 314 ns (37%) | 60 ns (7%) |  | 481 ns (56%) |
| count | 2.02 µs | 329 ns (16%) | 153 ns (8%) | 218 ns (11%) | 1.32 µs (65%) |
| status | 2.27 µs | 307 ns (14%) | 199 ns (9%) | 400 ns (18%) | 1.37 µs (60%) |
| rows | 685.97 µs | 284 ns (0%) | 404.48 µs (59%) | 295.27 µs (43%) | -14.06 µs (-2%) |
| document | 1.42 ms | 285 ns (0%) | 556.99 µs (39%) | 1.10 ms (77%) | -236.10 µs (-17%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 783 ns | 48 B | 0 | 0 ns | 224 B | 0 | 0 ms | 44, 44, 44 | 0 B | 4.3 MB | 20.83 ms |
| noop | peered | 20000 | 297 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 44, 44, 44 | 0 B | 32.0 KB | 14.96 ms |
| count | oahu | 20000 | 2.02 µs | 48 B | 0 | 0 ns | 535 B | 0 | 0 ms | 44, 44, 44 | 0 B | 10.2 MB | 16.77 ms |
| count | peered | 20000 | 590 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 44, 44, 44 | 0 B | 320.0 KB | 10.60 ms |
| status | oahu | 20000 | 2.26 µs | 48 B | 0 | 0 ns | 679 B | 0 | 0 ms | 44, 44, 44 | 0 B | 13.0 MB | 10.62 ms |
| status | peered-properties | 20000 | 1.51 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 9.60 ms |
| status | peered-call | 20000 | 1.09 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 9.14 ms |
| rows | oahu | 200 | 671.84 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.37 ms | 179.9 KB | 0 | 0 ms | 44, 44, 44 | 4.0 KB | 35.2 MB | 12.51 ms |
| rows | peered | 200 | 2.54 ms | 62.7 KB | 3 | 14.13 ms | 106.6 KB | 0 | 0 ms | 44, 44, 44 | 819.9 KB | 20.8 MB | 11.49 ms |
| rows | peered-kept | 200 | 28.86 ms | 143.4 KB | 7, of which 7 of generation 1 and 7 of 2 | 1237.18 ms | 108.6 KB | 5 | 51 ms | 44, 46044, 1044 | 11.9 MB | 4.8 MB | 18.06 ms |
| document | oahu | 100 | 1.37 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 488.00 µs | 2.0 MB | 0 | 0 ms | 44, 44, 44 | 416 B | 200.8 MB | 42.34 ms |
| document | peered | 100 | 1.57 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 13.68 ms |

