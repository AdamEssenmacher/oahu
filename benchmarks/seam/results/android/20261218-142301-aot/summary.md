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
| noop | oahu | 842 ns | 952 ns | 848 ns | 1.00× |  | 0 | 200 |
| noop | peered | 296 ns | 335 ns | 311 ns | 0.35× |  | 0 | 200 |
| count | oahu | 2.06 µs | 2.21 µs | 2.05 µs | 1.00× |  | 0 | 200 |
| count | peered | 562 ns | 631 ns | 574 ns | 0.27× |  | 0 | 200 |
| status | oahu | 2.14 µs | 2.35 µs | 2.15 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.44 µs | 1.54 µs | 1.45 µs | 0.67× |  | 0 | 200 |
| status | peered-call | 989 ns | 1.09 µs | 1.01 µs | 0.46× |  | 0 | 200 |
| rows | oahu | 688.80 µs | 717.94 µs | 687.32 µs | 1.00× | 56.60 µs | 0 | 60 |
| rows | peered | 2.51 ms | 2.62 ms | 2.51 ms | 3.64× | 57.15 µs | 0 | 60 |
| document | oahu | 1.40 ms | 2.60 ms | 1.58 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.62 ms | 1.70 ms | 1.63 ms | 1.16× | 1.40 ms | 0 | 40 |
| blob | oahu | 675.35 µs | 934.20 µs | 744.01 µs | 1.00× | 1.37 ms | 0 | 40 |
| blob | peered | 392.99 µs | 467.04 µs | 393.31 µs | 0.58× | 1.42 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 866 ns | 842 ns | 1.03× |
| noop | peered | 296 ns | 296 ns | 1.00× |
| count | oahu | 2.04 µs | 2.06 µs | 0.99× |
| count | peered | 551 ns | 562 ns | 0.98× |
| status | oahu | 2.22 µs | 2.14 µs | 1.04× |
| status | peered-properties | 1.44 µs | 1.44 µs | 1.00× |
| status | peered-call | 1.03 µs | 989 ns | 1.04× |
| rows | oahu | 686.97 µs | 688.80 µs | 1.00× |
| rows | peered | 2.60 ms | 2.51 ms | 1.03× |
| document | oahu | 1.40 ms | 1.40 ms | 1.00× |
| document | peered | 1.61 ms | 1.62 ms | 0.99× |
| blob | oahu | 799.44 µs | 675.35 µs | 1.18× |
| blob | peered | 371.09 µs | 392.99 µs | 0.94× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 862 ns | 319 ns (37%) | 58 ns (7%) |  | 486 ns (56%) |
| count | 2.00 µs | 320 ns (16%) | 144 ns (7%) | 206 ns (10%) | 1.33 µs (67%) |
| status | 2.20 µs | 322 ns (15%) | 208 ns (9%) | 396 ns (18%) | 1.27 µs (58%) |
| rows | 681.70 µs | 264 ns (0%) | 409.65 µs (60%) | 298.93 µs (44%) | -27.14 µs (-4%) |
| document | 1.54 ms | 285 ns (0%) | 539.43 µs (35%) | 1.12 ms (73%) | -117.21 µs (-8%) |
| blob | 846.43 µs | 284 ns (0%) | 373.19 µs (44%) | 428.18 µs (51%) | 44.78 µs (5%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 921 ns | 48 B | 0 | 0 ns | 224 B | 0 | 0 ms | 44, 44, 44 | 0 B | 4.3 MB | 17.59 ms |
| noop | peered | 20000 | 297 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 44, 44, 44 | 0 B | 32.0 KB | 11.89 ms |
| count | oahu | 20000 | 1.97 µs | 48 B | 0 | 0 ns | 535 B | 0 | 0 ms | 44, 44, 44 | 0 B | 10.2 MB | 13.06 ms |
| count | peered | 20000 | 572 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 44, 44, 44 | 0 B | 320.0 KB | 5.91 ms |
| status | oahu | 20000 | 2.28 µs | 48 B | 0 | 0 ns | 679 B | 0 | 0 ms | 44, 44, 44 | 0 B | 13.0 MB | 16.68 ms |
| status | peered-properties | 20000 | 1.47 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 12.08 ms |
| status | peered-call | 20000 | 1.05 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 11.32 ms |
| rows | oahu | 200 | 693.68 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.08 ms | 179.9 KB | 0 | 0 ms | 44, 44, 44 | 4.0 KB | 35.2 MB | 16.15 ms |
| rows | peered | 200 | 2.54 ms | 62.7 KB | 3 | 14.30 ms | 106.6 KB | 0 | 0 ms | 44, 44, 44 | 820.0 KB | 20.8 MB | 37.37 ms |
| rows | peered-kept | 200 | 27.08 ms | 143.5 KB | 9, of which 9 of generation 1 and 9 of 2 | 1157.79 ms | 108.6 KB | 5 | 44 ms | 44, 46044, 1044 | 11.2 MB | 4.8 MB | 196.60 ms |
| document | oahu | 100 | 1.37 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 452.00 µs | 2.0 MB | 0 | 0 ms | 44, 44, 44 | 352 B | 200.8 MB | 61.90 ms |
| document | peered | 100 | 1.54 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 15.59 ms |
| blob | oahu | 100 | 1.01 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.18 ms | 1.0 MB | 1 | 37 ms | 44, 44, 44 | 144 B | 87.4 MB | 15.77 ms |
| blob | peered | 100 | 342.42 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 17.35 ms |

