## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: True
- driver: kotlin
- processors: 8
- mainThreadCpu: 7 of 3105000 kHz
- checked, both models holding the same values after: noop, count, status, rows, document, blob, memory
- checked before the record was timed: each transport made both changes
- checked in the split: the replayed model holds the rows; the document and the blob

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 748 ns | 840 ns | 755 ns | 1.00× |  | 0 | 200 |
| noop | peered | 205 ns | 252 ns | 211 ns | 0.27× |  | 0 | 200 |
| count | oahu | 1.70 µs | 1.82 µs | 1.69 µs | 1.00× |  | 0 | 200 |
| count | peered | 414 ns | 483 ns | 435 ns | 0.24× |  | 0 | 200 |
| status | oahu | 1.92 µs | 2.01 µs | 1.89 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.13 µs | 1.20 µs | 1.14 µs | 0.59× |  | 0 | 200 |
| status | peered-call | 814 ns | 888 ns | 824 ns | 0.42× |  | 0 | 200 |
| rows | oahu | 582.46 µs | 615.97 µs | 580.26 µs | 1.00× | 56.48 µs | 0 | 60 |
| rows | peered | 1.91 ms | 2.03 ms | 1.92 ms | 3.27× | 57.13 µs | 0 | 60 |
| document | oahu | 1.39 ms | 1.88 ms | 1.52 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.59 ms | 1.66 ms | 1.59 ms | 1.14× | 1.38 ms | 0 | 40 |
| blob | oahu | 671.51 µs | 993.12 µs | 739.84 µs | 1.00× | 1.37 ms | 0 | 40 |
| blob | peered | 364.36 µs | 498.98 µs | 383.06 µs | 0.54× | 1.38 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.27 µs | 748 ns | 1.70× |
| noop | peered | 327 ns | 205 ns | 1.60× |
| count | oahu | 1.81 µs | 1.70 µs | 1.07× |
| count | peered | 558 ns | 414 ns | 1.35× |
| status | oahu | 2.02 µs | 1.92 µs | 1.05× |
| status | peered-properties | 1.27 µs | 1.13 µs | 1.12× |
| status | peered-call | 862 ns | 814 ns | 1.06× |
| rows | oahu | 952.39 µs | 582.46 µs | 1.64× |
| rows | peered | 2.01 ms | 1.91 ms | 1.06× |
| document | oahu | 1.89 ms | 1.39 ms | 1.36× |
| document | peered | 1.60 ms | 1.59 ms | 1.01× |
| blob | oahu | 749.33 µs | 671.51 µs | 1.12× |
| blob | peered | 347.76 µs | 364.36 µs | 0.95× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 733 ns | 349 ns (48%) | 56 ns (8%) |  | 329 ns (45%) |
| count | 1.68 µs | 328 ns (20%) | 118 ns (7%) | 215 ns (13%) | 1.02 µs (61%) |
| status | 1.89 µs | 355 ns (19%) | 149 ns (8%) | 404 ns (21%) | 981 ns (52%) |
| rows | 571.17 µs | 285 ns (0%) | 271.32 µs (48%) | 306.66 µs (54%) | -7.10 µs (-1%) |
| document | 1.44 ms | 285 ns (0%) | 552.57 µs (38%) | 1.13 ms (78%) | -239.69 µs (-17%) |
| blob | 888.25 µs | 285 ns (0%) | 399.54 µs (45%) | 417.89 µs (47%) | 70.54 µs (8%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 731 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.1 KB | 5.0 MB | 19.82 ms |
| noop | peered | 20000 | 203 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 848 B | 32.0 KB | 12.20 ms |
| count | oahu | 20000 | 1.65 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.4 KB | 10.9 MB | 15.07 ms |
| count | peered | 20000 | 418 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 13.07 ms |
| status | oahu | 20000 | 1.93 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.3 KB | 13.6 MB | 33.36 ms |
| status | peered-properties | 20000 | 1.17 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 13.31 ms |
| status | peered-call | 20000 | 840 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 11.11 ms |
| rows | oahu | 200 | 588.66 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.00 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 13.24 ms |
| rows | peered | 200 | 1.90 ms | 62.8 KB | 3 | 13.74 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 20.53 ms |
| rows | peered-kept | 200 | 27.26 ms | 143.6 KB | 12, of which 12 of generation 1 and 12 of 2 | 1201.12 ms | 108.6 KB | 5 | 48 ms | 45, 46045, 1045 | 12.2 MB | 4.8 MB | 61.97 ms |
| document | oahu | 100 | 1.33 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 641.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 52.05 ms |
| document | peered | 100 | 1.53 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 46.63 ms |
| blob | oahu | 100 | 1.05 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.35 ms | 1.0 MB | 1 | 39 ms | 45, 45, 45 | 0 B | 78.4 MB | 32.43 ms |
| blob | peered | 100 | 343.45 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 54.89 ms |

