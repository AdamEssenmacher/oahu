## Pixel 9 Pro XL Android 17

- platform: android
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: True
- dynamicCodeCompiled: True
- driver: kotlin
- processors: 8
- mainThreadCpu: 7 of 3105000 kHz
- checked, both models holding the same values after: noop, count, status, rows, document
- checked in the split: the replayed model holds the rows and the document

| Case | Transport | Median | 95th | Mean | Against Oahu | Read | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 684 ns | 796 ns | 697 ns | 1.00× |  | 0 | 200 |
| noop | peered | 209 ns | 315 ns | 234 ns | 0.31× |  | 0 | 200 |
| count | oahu | 1.59 µs | 1.84 µs | 1.62 µs | 1.00× |  | 0 | 200 |
| count | peered | 408 ns | 469 ns | 426 ns | 0.26× |  | 0 | 200 |
| status | oahu | 6.25 µs | 8.55 µs | 6.20 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.47 µs | 2.17 µs | 1.46 µs | 0.24× |  | 0 | 200 |
| status | peered-call | 1.16 µs | 1.32 µs | 1.09 µs | 0.19× |  | 0 | 200 |
| rows | oahu | 5.53 ms | 6.75 ms | 5.66 ms | 1.00× | 62.95 µs | 0 | 60 |
| rows | peered | 2.18 ms | 3.77 ms | 2.24 ms | 0.39× | 65.55 µs | 0 | 60 |
| document | oahu | 3.98 ms | 7.26 ms | 4.25 ms | 1.00× | 1.50 ms | 0 | 40 |
| document | peered | 1.68 ms | 1.89 ms | 1.70 ms | 0.42× | 1.59 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.79 µs | 684 ns | 2.61× |
| noop | peered | 1.10 µs | 209 ns | 5.25× |
| count | oahu | 3.27 µs | 1.59 µs | 2.05× |
| count | peered | 983 ns | 408 ns | 2.41× |
| status | oahu | 9.43 µs | 6.25 µs | 1.51× |
| status | peered-properties | 3.36 µs | 1.47 µs | 2.28× |
| status | peered-call | 2.50 µs | 1.16 µs | 2.16× |
| rows | oahu | 6.15 ms | 5.53 ms | 1.11× |
| rows | peered | 3.98 ms | 2.18 ms | 1.83× |
| document | oahu | 3.45 ms | 3.98 ms | 0.87× |
| document | peered | 1.63 ms | 1.68 ms | 0.97× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 1.02 µs | 437 ns (43%) | 57 ns (6%) |  | 524 ns (51%) |
| count | 1.61 µs | 297 ns (18%) | 116 ns (7%) | 176 ns (11%) | 1.02 µs (63%) |
| status | 6.10 µs | 371 ns (6%) | 207 ns (3%) | 4.57 µs (75%) | 952 ns (16%) |
| rows | 5.49 ms | 366 ns (0%) | 290.06 µs (5%) | 5.42 ms (99%) | -218.97 µs (-4%) |
| document | 4.14 ms | 447 ns (0%) | 181.64 µs (4%) | 4.01 ms (97%) | -51.43 µs (-1%) |

