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
| noop | oahu | 1.15 µs | 1.49 µs | 1.18 µs | 1.00× |  | 0 | 200 |
| noop | peered | 396 ns | 405 ns | 409 ns | 0.34× |  | 0 | 200 |
| count | oahu | 2.58 µs | 2.89 µs | 2.60 µs | 1.00× |  | 0 | 200 |
| count | peered | 717 ns | 956 ns | 744 ns | 0.28× |  | 0 | 200 |
| status | oahu | 9.20 µs | 10.40 µs | 8.93 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 2.50 µs | 2.86 µs | 2.53 µs | 0.27× |  | 0 | 200 |
| status | peered-call | 1.72 µs | 2.03 µs | 1.73 µs | 0.19× |  | 0 | 200 |
| rows | oahu | 6.21 ms | 7.05 ms | 6.18 ms | 1.00× | 63.50 µs | 0 | 60 |
| rows | peered | 3.05 ms | 3.63 ms | 3.20 ms | 0.49× | 58.63 µs | 0 | 60 |
| document | oahu | 3.68 ms | 4.24 ms | 3.84 ms | 1.00× | 1.42 ms | 0 | 40 |
| document | peered | 1.55 ms | 1.93 ms | 1.59 ms | 0.42× | 1.51 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.42 µs | 1.15 µs | 1.24× |
| noop | peered | 783 ns | 396 ns | 1.98× |
| count | oahu | 2.59 µs | 2.58 µs | 1.00× |
| count | peered | 715 ns | 717 ns | 1.00× |
| status | oahu | 5.79 µs | 9.20 µs | 0.63× |
| status | peered-properties | 2.00 µs | 2.50 µs | 0.80× |
| status | peered-call | 1.24 µs | 1.72 µs | 0.72× |
| rows | oahu | 6.19 ms | 6.21 ms | 1.00× |
| rows | peered | 3.06 ms | 3.05 ms | 1.01× |
| document | oahu | 3.61 ms | 3.68 ms | 0.98× |
| document | peered | 1.44 ms | 1.55 ms | 0.93× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 1.11 µs | 300 ns (27%) | 100 ns (9%) |  | 707 ns (64%) |
| count | 2.64 µs | 306 ns (12%) | 236 ns (9%) | 170 ns (6%) | 1.93 µs (73%) |
| status | 5.91 µs | 309 ns (5%) | 320 ns (5%) | 2.82 µs (48%) | 2.46 µs (42%) |
| rows | 6.24 ms | 406 ns (0%) | 544.09 µs (9%) | 5.17 ms (83%) | 530.82 µs (9%) |
| document | 3.59 ms | 326 ns (0%) | 166.46 µs (5%) | 3.66 ms (102%) | -239.83 µs (-7%) |

