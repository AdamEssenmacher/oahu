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
| noop | oahu | 749 ns | 867 ns | 757 ns | 1.00× |  | 0 | 200 |
| noop | peered | 206 ns | 248 ns | 213 ns | 0.27× |  | 0 | 200 |
| count | oahu | 1.72 µs | 1.85 µs | 1.72 µs | 1.00× |  | 0 | 200 |
| count | peered | 414 ns | 503 ns | 434 ns | 0.24× |  | 0 | 200 |
| status | oahu | 1.95 µs | 2.11 µs | 1.93 µs | 1.00× |  | 0 | 200 |
| status | peered-properties | 1.15 µs | 1.23 µs | 1.15 µs | 0.59× |  | 0 | 200 |
| status | peered-call | 832 ns | 931 ns | 846 ns | 0.43× |  | 0 | 200 |
| rows | oahu | 572.69 µs | 608.15 µs | 569.67 µs | 1.00× | 56.48 µs | 0 | 60 |
| rows | peered | 1.90 ms | 2.03 ms | 1.91 ms | 3.32× | 56.82 µs | 0 | 60 |
| document | oahu | 1.40 ms | 1.82 ms | 1.46 ms | 1.00× | 1.37 ms | 0 | 40 |
| document | peered | 1.61 ms | 1.65 ms | 1.61 ms | 1.15× | 1.39 ms | 0 | 40 |
| blob | oahu | 688.60 µs | 924.97 µs | 753.01 µs | 1.00× | 1.37 ms | 0 | 40 |
| blob | peered | 408.45 µs | 476.89 µs | 395.69 µs | 0.59× | 1.40 ms | 0 | 40 |

The cases ran twice, and the table above is the second pass. The first, beside it:

| Case | Transport | First pass | Second pass | First against second |
| --- | --- | ---: | ---: | ---: |
| noop | oahu | 1.33 µs | 749 ns | 1.77× |
| noop | peered | 350 ns | 206 ns | 1.70× |
| count | oahu | 1.74 µs | 1.72 µs | 1.01× |
| count | peered | 555 ns | 414 ns | 1.34× |
| status | oahu | 2.06 µs | 1.95 µs | 1.06× |
| status | peered-properties | 1.27 µs | 1.15 µs | 1.10× |
| status | peered-call | 835 ns | 832 ns | 1.00× |
| rows | oahu | 980.61 µs | 572.69 µs | 1.71× |
| rows | peered | 2.07 ms | 1.90 ms | 1.09× |
| document | oahu | 1.85 ms | 1.40 ms | 1.32× |
| document | peered | 1.60 ms | 1.61 ms | 0.99× |
| blob | oahu | 708.54 µs | 688.60 µs | 1.03× |
| blob | peered | 399.78 µs | 408.45 µs | 0.98× |

Where an Oahu call's time goes. Each part ran apart from the others; the crossing is what the whole call
takes beyond them.

| Case | Whole call | Kotlin: encode and call | C#: run and encode | Kotlin: decode and apply | Crossing, by subtraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| noop | 753 ns | 340 ns (45%) | 59 ns (8%) |  | 354 ns (47%) |
| count | 1.76 µs | 319 ns (18%) | 118 ns (7%) | 212 ns (12%) | 1.11 µs (63%) |
| status | 1.95 µs | 336 ns (17%) | 144 ns (7%) | 400 ns (20%) | 1.07 µs (55%) |
| rows | 563.97 µs | 285 ns (0%) | 259.15 µs (46%) | 299.93 µs (53%) | 4.60 µs (1%) |
| document | 1.40 ms | 285 ns (0%) | 561.20 µs (40%) | 1.18 ms (84%) | -342.47 µs (-24%) |
| blob | 871.34 µs | 285 ns (0%) | 376.16 µs (43%) | 390.62 µs (45%) | 104.27 µs (12%) |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Java allocated, a call | ART collections | ART collecting | Global references: before, highest, after collecting | Native heap, highest over start | Java heap, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 779 ns | 56 B | 0 | 0 ns | 263 B | 0 | 0 ms | 45, 45, 45 | 1.1 KB | 5.0 MB | 20.32 ms |
| noop | peered | 20000 | 206 ns | 0 B | 0 | 0 ns | 0 B | 0 | 0 ms | 45, 45, 45 | 768 B | 32.0 KB | 11.25 ms |
| count | oahu | 20000 | 1.74 µs | 56 B | 0 | 0 ns | 568 B | 0 | 0 ms | 45, 45, 45 | 10.2 KB | 10.9 MB | 15.74 ms |
| count | peered | 20000 | 442 ns | 0 B | 0 | 0 ns | 15 B | 0 | 0 ms | 45, 45, 45 | 1.4 KB | 320.0 KB | 7.48 ms |
| status | oahu | 20000 | 1.95 µs | 56 B | 0 | 0 ns | 712 B | 0 | 0 ms | 45, 45, 45 | 9.2 KB | 13.6 MB | 33.65 ms |
| status | peered-properties | 20000 | 1.18 µs | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 18.08 ms |
| status | peered-call | 20000 | 852 ns | 0 B | 0 | 0 ns | 64 B | 0 | 0 ms | 45, 45, 45 | 0 B | 1.2 MB | 16.89 ms |
| rows | oahu | 200 | 581.83 µs | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.80 ms | 179.9 KB | 0 | 0 ms | 45, 45, 45 | 4.0 KB | 35.2 MB | 12.82 ms |
| rows | peered | 200 | 1.91 ms | 62.8 KB | 3 | 13.97 ms | 106.6 KB | 0 | 0 ms | 45, 45, 45 | 816.0 KB | 20.8 MB | 34.84 ms |
| rows | peered-kept | 200 | 29.88 ms | 143.6 KB | 10, of which 10 of generation 1 and 10 of 2 | 1588.46 ms | 108.6 KB | 5 | 45 ms | 45, 46045, 1045 | 13.5 MB | 4.8 MB | 207.85 ms |
| document | oahu | 100 | 1.38 ms | 1.0 MB | 1, of which 1 of generation 1 and 1 of 2 | 651.00 µs | 2.0 MB | 0 | 0 ms | 45, 45, 45 | 5.5 KB | 200.8 MB | 63.44 ms |
| document | peered | 100 | 1.58 ms | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 51.24 ms |
| blob | oahu | 100 | 1.08 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.39 ms | 1.0 MB | 1 | 33 ms | 45, 45, 45 | 128 B | 76.4 MB | 31.11 ms |
| blob | peered | 100 | 359.76 µs | 0 B | 0 | 0 ns | 1.0 MB | 0 | 0 ms | 45, 45, 45 | 0 B | 100.4 MB | 20.12 ms |

