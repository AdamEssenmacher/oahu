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
| noop | oahu | 861 ns | 963 ns | 866 ns | 1.00× |  | 0 | 200 |
| noop | peered | 295 ns | 334 ns | 307 ns | 0.34× |  | 0 | 200 |
| count | oahu | 2.06 µs | 2.22 µs | 2.05 µs | 1.00× |  | 0 | 200 |
| count | peered | 540 ns | 610 ns | 552 ns | 0.26× |  | 0 | 200 |
| status | oahu | 2.29 µs | 2.47 µs | 2.29 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.48 µs | 1.54 µs | 1.48 µs | 0.65× |  | 0 | 200 |
| status | peered-call | 1.01 µs | 1.09 µs | 1.02 µs | 0.44× |  | 0 | 200 |
| rows | oahu | 683.35 µs | 715.29 µs | 679.48 µs | 1.00× | 56.44 µs | 0 | 60 |
| rows | peered | 2.46 ms | 2.53 ms | 2.47 ms | 3.60× | 56.76 µs | 0 | 60 |
| document | oahu | 1.40 ms | 1.84 ms | 1.47 ms | 1.00× | 1.38 ms | 0 | 40 |
| document | peered | 1.62 ms | 1.66 ms | 1.61 ms | 1.16× | 1.41 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 875 ns | 861 ns | 1.02× |
| noop | peered | 295 ns | 295 ns | 1.00× |
| count | oahu | 2.04 µs | 2.06 µs | 0.99× |
| count | peered | 542 ns | 540 ns | 1.00× |
| status | oahu | 2.24 µs | 2.29 µs | 0.98× |
| status | peered-properties | 1.43 µs | 1.48 µs | 0.97× |
| status | peered-call | 1.03 µs | 1.01 µs | 1.02× |
| rows | oahu | 678.12 µs | 683.35 µs | 0.99× |
| rows | peered | 2.59 ms | 2.46 ms | 1.05× |
| document | oahu | 1.42 ms | 1.40 ms | 1.01× |
| document | peered | 1.61 ms | 1.62 ms | 1.00× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 866 ns | 328 ns (38%) | 62 ns (7%) |  | 476 ns (55%) |
| count | 2.01 µs | 317 ns (16%) | 147 ns (7%) | 221 ns (11%) | 1.32 µs (66%) |
| status | 2.25 µs | 311 ns (14%) | 204 ns (9%) | 361 ns (16%) | 1.37 µs (61%) |
| rows | 674.54 µs | 264 ns (0%) | 397.28 µs (59%) | 286.32 µs (42%) | -9.32 µs (-1%) |
| document | 1.45 ms | 284 ns (0%) | 551.21 µs (38%) | 1.15 ms (80%) | -257.87 µs (-18%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 865 ns | 48 B | 0 | 0 ns | 224 B | 0 | 0 ms | 44, 44, 44 | 0 B | 4.3 MB | 10.16 ms |
| noop | peered | 20000 | 300 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 44, 44, 44 | 0 B | 32.0 KB | 24.92 ms |
| count | oahu | 20000 | 2.08 µs | 48 B | 0 | 0 ns | 535 B | 0 | 0 ms | 44, 44, 44 | 0 B | 10.2 MB | 16.74 ms |
| count | peered | 20000 | 561 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 44, 44, 44 | 0 B | 320.0 KB | 11.03 ms |
| status | oahu | 20000 | 2.41 µs | 48 B | 0 | 0 ns | 679 B | 0 | 0 ms | 44, 44, 44 | 0 B | 13.0 MB | 13.23 ms |
| status | peered-properties | 20000 | 1.50 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 10.20 ms |
| status | peered-call | 20000 | 1.05 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 25.78 ms |
| rows | oahu | 200 | 690.00 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 3.39 ms | 179.9 KB | 0 | 0 ms | 44, 44, 44 | 4.0 KB | 35.2 MB | 17.85 ms |
| rows | peered | 200 | 2.52 ms | 62.7 KB | 3 | 13.61 ms | 106.6 KB | 0 | 0 ms | 44, 44, 44 | 819.9 KB | 20.8 MB | 14.59 ms |
| rows | peered-kept | 200 | 27.59 ms | 143.5 KB | 10, of which 10 of generation 1 and 10 of 2 | 1175.25 ms | 108.6 KB | 5 | 47 ms | 44, 46044, 1044 | 11.0 MB | 4.8 MB | 175.74 ms |
| document | oahu | 100 | 1.38 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 534.00 µs | 2.0 MB | 0 | 0 ms | 44, 44, 44 | 416 B | 200.8 MB | 53.44 ms |
| document | peered | 100 | 1.56 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 13.71 ms |

