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
| noop | oahu | 849 ns | 935 ns | 851 ns | 1.00× |  | 0 | 200 |
| noop | peered | 295 ns | 333 ns | 301 ns | 0.35× |  | 0 | 200 |
| count | oahu | 2.04 µs | 2.27 µs | 2.03 µs | 1.00× |  | 0 | 200 |
| count | peered | 543 ns | 616 ns | 560 ns | 0.27× |  | 0 | 200 |
| status | oahu | 2.27 µs | 2.37 µs | 2.26 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.47 µs | 1.54 µs | 1.47 µs | 0.65× |  | 0 | 200 |
| status | peered-call | 1.04 µs | 1.12 µs | 1.04 µs | 0.46× |  | 0 | 200 |
| rows | oahu | 693.30 µs | 721.84 µs | 692.09 µs | 1.00× | 56.44 µs | 0 | 60 |
| rows | peered | 2.49 ms | 2.55 ms | 2.48 ms | 3.59× | 57.13 µs | 0 | 60 |
| document | oahu | 1.39 ms | 1.83 ms | 1.45 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.63 ms | 1.66 ms | 1.63 ms | 1.18× | 1.41 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 841 ns | 849 ns | 0.99× |
| noop | peered | 296 ns | 295 ns | 1.00× |
| count | oahu | 1.99 µs | 2.04 µs | 0.98× |
| count | peered | 552 ns | 543 ns | 1.02× |
| status | oahu | 2.18 µs | 2.27 µs | 0.96× |
| status | peered-properties | 1.41 µs | 1.47 µs | 0.96× |
| status | peered-call | 1.01 µs | 1.04 µs | 0.97× |
| rows | oahu | 647.79 µs | 693.30 µs | 0.93× |
| rows | peered | 2.43 ms | 2.49 ms | 0.98× |
| document | oahu | 1.37 ms | 1.39 ms | 0.99× |
| document | peered | 1.60 ms | 1.63 ms | 0.98× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 896 ns | 332 ns (37%) | 56 ns (6%) |  | 507 ns (57%) |
| count | 2.01 µs | 316 ns (16%) | 143 ns (7%) | 201 ns (10%) | 1.35 µs (67%) |
| status | 2.27 µs | 306 ns (14%) | 197 ns (9%) | 384 ns (17%) | 1.38 µs (61%) |
| rows | 674.64 µs | 285 ns (0%) | 402.02 µs (60%) | 288.43 µs (43%) | -16.09 µs (-2%) |
| document | 1.80 ms | 284 ns (0%) | 551.55 µs (31%) | 1.14 ms (63%) | 107.04 µs (6%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 846 ns | 48 B | 0 | 0 ns | 224 B | 0 | 0 ms | 44, 44, 44 | 0 B | 4.3 MB | 16.79 ms |
| noop | peered | 20000 | 298 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 44, 44, 44 | 0 B | 32.0 KB | 19.39 ms |
| count | oahu | 20000 | 2.10 µs | 48 B | 0 | 0 ns | 535 B | 0 | 0 ms | 44, 44, 44 | 0 B | 10.2 MB | 16.56 ms |
| count | peered | 20000 | 573 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 44, 44, 44 | 0 B | 320.0 KB | 16.70 ms |
| status | oahu | 20000 | 2.28 µs | 48 B | 0 | 0 ns | 679 B | 0 | 0 ms | 44, 44, 44 | 0 B | 13.0 MB | 14.58 ms |
| status | peered-properties | 20000 | 1.49 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 12.19 ms |
| status | peered-call | 20000 | 1.06 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 44, 44, 44 | 0 B | 1.2 MB | 7.88 ms |
| rows | oahu | 200 | 693.44 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.94 ms | 179.9 KB | 0 | 0 ms | 44, 44, 44 | 4.0 KB | 35.2 MB | 32.80 ms |
| rows | peered | 200 | 2.55 ms | 62.7 KB | 3 | 15.12 ms | 106.6 KB | 0 | 0 ms | 44, 44, 44 | 819.9 KB | 20.8 MB | 16.52 ms |
| rows | peered-kept | 200 | 29.69 ms | 143.4 KB | 7, of which 7 of generation 1 and 7 of 2 | 86.83 ms | 108.3 KB | 4 | 42 ms | 44, 46044, 1044 | 13.4 MB | 4.8 MB | 41.52 ms |
| document | oahu | 100 | 1.39 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 578.00 µs | 2.0 MB | 0 | 0 ms | 44, 44, 44 | 416 B | 200.8 MB | 46.16 ms |
| document | peered | 100 | 1.53 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 44, 44, 44 | 0 B | 100.4 MB | 55.77 ms |

