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
| noop | oahu | 850 ns | 962 ns | 863 ns | 1.00× |  | 0 | 200 |
| noop | peered | 297 ns | 335 ns | 303 ns | 0.35× |  | 0 | 200 |
| count | oahu | 2.02 µs | 2.18 µs | 2.01 µs | 1.00× |  | 0 | 200 |
| count | peered | 541 ns | 619 ns | 562 ns | 0.27× |  | 0 | 200 |
| status | oahu | 2.24 µs | 2.44 µs | 2.25 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.49 µs | 1.56 µs | 1.48 µs | 0.66× |  | 0 | 200 |
| status | peered-call | 1.03 µs | 1.11 µs | 1.03 µs | 0.46× |  | 0 | 200 |
| rows | oahu | 687.87 µs | 711.39 µs | 682.56 µs | 1.00× | 56.56 µs | 0 | 60 |
| rows | peered | 2.50 ms | 2.56 ms | 2.49 ms | 3.63× | 57.68 µs | 0 | 60 |
| document | oahu | 1.38 ms | 1.89 ms | 1.47 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.62 ms | 1.68 ms | 1.61 ms | 1.17× | 1.41 ms | 0 | 40 |
| blob | oahu | 674.44 µs | 913.41 µs | 733.22 µs | 1.00× | 1.36 ms | 0 | 40 |
| blob | peered | 399.80 µs | 475.75 µs | 401.45 µs | 0.59× | 1.40 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 860 ns | 850 ns | 1.01× |
| noop | peered | 297 ns | 297 ns | 1.00× |
| count | oahu | 2.06 µs | 2.02 µs | 1.02× |
| count | peered | 551 ns | 541 ns | 1.02× |
| status | oahu | 2.23 µs | 2.24 µs | 1.00× |
| status | peered-properties | 1.45 µs | 1.49 µs | 0.97× |
| status | peered-call | 999 ns | 1.03 µs | 0.97× |
| rows | oahu | 676.72 µs | 687.87 µs | 0.98× |
| rows | peered | 2.63 ms | 2.50 ms | 1.05× |
| document | oahu | 1.40 ms | 1.38 ms | 1.01× |
| document | peered | 1.62 ms | 1.62 ms | 1.00× |
| blob | oahu | 666.59 µs | 674.44 µs | 0.99× |
| blob | peered | 429.61 µs | 399.80 µs | 1.07× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 853 ns | 320 ns (37%) | 59 ns (7%) |  | 474 ns (56%) |
| count | 2.00 µs | 316 ns (16%) | 142 ns (7%) | 215 ns (11%) | 1.32 µs (66%) |
| status | 2.21 µs | 310 ns (14%) | 206 ns (9%) | 362 ns (16%) | 1.33 µs (60%) |
| rows | 674.80 µs | 285 ns (0%) | 410.69 µs (61%) | 305.13 µs (45%) | -41.30 µs (-6%) |
| document | 1.62 ms | 284 ns (0%) | 551.25 µs (34%) | 1.12 ms (70%) | -60.32 µs (-4%) |
| blob | 853.60 µs | 285 ns (0%) | 361.19 µs (42%) | 433.15 µs (51%) | 58.98 µs (7%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 862 ns | 48 B | 0 | 0 ns | 224 B | 0 | 0 ms | 44, 44, 44 | 0 B | 4.3 MB | 17.58 ms |
| noop | peered | 20000 | 297 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 44, 44, 44 | 0 B | 32.0 KB | 11.88 ms |
| count | oahu | 20000 | 1.96 µs | 48 B | 0 | 0 ns | 535 B | 0 | 0 ms | 44, 44, 44 | 0 B | 10.2 MB | 15.62 ms |
| count | peered | 20000 | 563 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 44, 44, 44 | 0 B | 320.0 KB | 8.83 ms |
| status | oahu | 20000 | 2.18 µs | 48 B | 0 | 0 ns | 679 B | 0 | 0 ms | 44, 44, 44 | 0 B | 13.0 MB | 18.97 ms |
| status | peered-properties | 20000 | 1.46 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 12.08 ms |
| status | peered-call | 20000 | 1.04 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 9.99 ms |
| rows | oahu | 200 | 690.48 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.12 ms | 179.9 KB | 0 | 0 ms | 44, 44, 44 | 4.0 KB | 35.2 MB | 12.75 ms |
| rows | peered | 200 | 2.52 ms | 62.7 KB | 3 | 13.97 ms | 106.6 KB | 0 | 0 ms | 44, 44, 44 | 820.0 KB | 20.8 MB | 39.45 ms |
| rows | peered-kept | 200 | 27.80 ms | 143.5 KB | 10, of which 10 of generation 1 and 10 of 2 | 1166.84 ms | 108.6 KB | 5 | 51 ms | 44, 46044, 1044 | 11.0 MB | 4.8 MB | 217.88 ms |
| document | oahu | 100 | 1.35 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 473.00 µs | 2.0 MB | 0 | 0 ms | 44, 44, 44 | 416 B | 200.8 MB | 23.34 ms |
| document | peered | 100 | 1.57 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 33.79 ms |
| blob | oahu | 100 | 1.04 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 815.00 µs | 1.0 MB | 1 | 39 ms | 44, 44, 44 | 96 B | 97.4 MB | 13.67 ms |
| blob | peered | 100 | 344.61 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 11.97 ms |

