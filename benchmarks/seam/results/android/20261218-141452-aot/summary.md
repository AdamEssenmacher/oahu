## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: False
- dynamicCodeCompiled: False
- driver: kotlin
- processors: 8
- mainThreadCpu: 7 of 3105000 kHz
- checked, both models holding the same values after: noop, count, status, rows, document, blob, memory
- checked before the record was timed: each transport made both changes
- checked in the split: the replayed model holds the rows; the document and the blob

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 857 ns | 967 ns | 867 ns | 1.00× |  | 0 | 200 |
| noop | peered | 305 ns | 342 ns | 308 ns | 0.36× |  | 0 | 200 |
| count | oahu | 2.11 µs | 2.23 µs | 2.09 µs | 1.00× |  | 0 | 200 |
| count | peered | 561 ns | 637 ns | 577 ns | 0.27× |  | 0 | 200 |
| status | oahu | 2.27 µs | 2.44 µs | 2.28 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.50 µs | 1.57 µs | 1.50 µs | 0.66× |  | 0 | 200 |
| status | peered-call | 1.01 µs | 1.10 µs | 1.03 µs | 0.45× |  | 0 | 200 |
| rows | oahu | 690.47 µs | 725.59 µs | 690.32 µs | 1.00× | 56.68 µs | 0 | 60 |
| rows | peered | 2.54 ms | 2.62 ms | 2.54 ms | 3.68× | 56.93 µs | 0 | 60 |
| document | oahu | 1.41 ms | 1.81 ms | 1.48 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.62 ms | 1.66 ms | 1.62 ms | 1.15× | 1.41 ms | 0 | 40 |
| blob | oahu | 676.11 µs | 945.11 µs | 723.12 µs | 1.00× | 1.36 ms | 0 | 40 |
| blob | peered | 363.26 µs | 468.10 µs | 387.38 µs | 0.54× | 1.40 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 865 ns | 857 ns | 1.01× |
| noop | peered | 299 ns | 305 ns | 0.98× |
| count | oahu | 2.04 µs | 2.11 µs | 0.97× |
| count | peered | 553 ns | 561 ns | 0.99× |
| status | oahu | 2.28 µs | 2.27 µs | 1.01× |
| status | peered-properties | 1.47 µs | 1.50 µs | 0.98× |
| status | peered-call | 1.05 µs | 1.01 µs | 1.04× |
| rows | oahu | 685.83 µs | 690.47 µs | 0.99× |
| rows | peered | 2.65 ms | 2.54 ms | 1.04× |
| document | oahu | 1.40 ms | 1.41 ms | 0.99× |
| document | peered | 1.62 ms | 1.62 ms | 1.00× |
| blob | oahu | 671.79 µs | 676.11 µs | 0.99× |
| blob | peered | 417.85 µs | 363.26 µs | 1.15× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 858 ns | 328 ns (38%) | 57 ns (7%) |  | 473 ns (55%) |
| count | 2.00 µs | 318 ns (16%) | 145 ns (7%) | 212 ns (11%) | 1.32 µs (66%) |
| status | 2.25 µs | 308 ns (14%) | 203 ns (9%) | 404 ns (18%) | 1.34 µs (59%) |
| rows | 675.60 µs | 285 ns (0%) | 408.28 µs (60%) | 290.53 µs (43%) | -23.50 µs (-3%) |
| document | 1.72 ms | 285 ns (0%) | 546.92 µs (32%) | 1.14 ms (66%) | 31.35 µs (2%) |
| blob | 915.55 µs | 284 ns (0%) | 409.46 µs (45%) | 410.87 µs (45%) | 94.93 µs (10%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 820 ns | 48 B | 0 | 0 ns | 224 B | 0 | 0 ms | 44, 44, 44 | 0 B | 4.3 MB | 15.22 ms |
| noop | peered | 20000 | 299 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 44, 44, 44 | 0 B | 32.0 KB | 10.23 ms |
| count | oahu | 20000 | 1.98 µs | 48 B | 0 | 0 ns | 535 B | 0 | 0 ms | 44, 44, 44 | 0 B | 10.2 MB | 14.96 ms |
| count | peered | 20000 | 564 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 44, 44, 44 | 0 B | 320.0 KB | 7.09 ms |
| status | oahu | 20000 | 2.21 µs | 48 B | 0 | 0 ns | 679 B | 0 | 0 ms | 44, 44, 44 | 0 B | 13.0 MB | 31.49 ms |
| status | peered-properties | 20000 | 1.43 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 11.96 ms |
| status | peered-call | 20000 | 993 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 16.66 ms |
| rows | oahu | 200 | 692.82 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.07 ms | 179.9 KB | 0 | 0 ms | 44, 44, 44 | 4.0 KB | 35.2 MB | 21.24 ms |
| rows | peered | 200 | 2.54 ms | 62.7 KB | 3 | 14.28 ms | 106.6 KB | 0 | 0 ms | 44, 44, 44 | 820.0 KB | 20.8 MB | 8.91 ms |
| rows | peered-kept | 200 | 28.86 ms | 143.4 KB | 7, of which 7 of generation 1 and 7 of 2 | 1186.88 ms | 108.6 KB | 5 | 56 ms | 44, 46044, 1044 | 13.0 MB | 4.8 MB | 37.06 ms |
| document | oahu | 100 | 1.43 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 469.00 µs | 2.0 MB | 0 | 0 ms | 44, 44, 44 | 416 B | 200.8 MB | 46.27 ms |
| document | peered | 100 | 1.71 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 24.99 ms |
| blob | oahu | 100 | 987.44 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.19 ms | 1.0 MB | 1 | 29 ms | 44, 44, 44 | 96 B | 57.3 MB | 21.04 ms |
| blob | peered | 100 | 341.34 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 41.17 ms |

