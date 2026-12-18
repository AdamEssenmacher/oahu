## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: False
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document, blob, memory
- checked before the record was timed: each transport made both changes

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 770 ns | 1.11 µs | 919 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 59 ns | 85 ns | 65 ns | 0.08× |  |  | 0 | 200 |
| count | oahu | 1.88 µs | 1.91 µs | 1.89 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.62 µs | 1.62 µs | 1.62 µs | 0.86× |  |  | 0 | 200 |
| status | oahu | 2.21 µs | 2.25 µs | 2.22 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.41 µs | 7.68 µs | 7.43 µs | 3.36× |  |  | 0 | 200 |
| status | peered-call | 1.95 µs | 1.98 µs | 1.95 µs | 0.88× |  |  | 0 | 200 |
| rows | oahu | 1.57 ms | 1.59 ms | 1.58 ms | 1.00× | 257.73 µs | 330.08 µs | 0 | 60 |
| rows | peered | 5.09 ms | 7.61 ms | 5.28 ms | 3.24× | 424.50 µs | 511.77 µs | 4 | 60 |
| document | oahu | 2.55 ms | 2.66 ms | 2.56 ms | 1.00× | 1.58 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.23 ms | 1.44 ms | 1.23 ms | 0.48× | 10.64 ms | 11.82 ms | 0 | 40 |
| blob | oahu | 253.21 µs | 319.88 µs | 258.89 µs | 1.00× | 98.75 µs |  | 0 | 40 |
| blob | peered | 133.63 µs | 164.25 µs | 136.34 µs | 0.53× | 99.12 µs |  | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 662 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 689.04 µs |
| noop | peered | 20000 | 157 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 640 B | 555.00 µs |
| count | oahu | 20000 | 2.03 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 759.50 µs |
| count | peered | 20000 | 1.75 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 568.04 µs |
| status | oahu | 20000 | 2.35 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 759.67 µs |
| status | peered-properties | 20000 | 7.58 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 651.88 µs |
| status | peered-call | 20000 | 2.06 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 601.08 µs |
| rows | oahu | 200 | 1.71 ms | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.04 ms | 176.0 KB | 48.0 KB | 12.5 KB | 1.12 ms |
| rows | peered | 200 | 5.54 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 44.31 ms | 8.9 MB | 6.2 MB | 361.6 KB | 10.28 ms |
| rows | peered-kept | 200 | 5.81 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 128.06 ms | 58.8 MB | 40.2 MB | 25.6 MB | 25.55 ms |
| document | oahu | 100 | 2.77 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.07 ms | 69.0 MB | 1.1 MB | 160 B | 1.82 ms |
| document | peered | 100 | 1.27 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.08 ms |
| blob | oahu | 100 | 458.83 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.83 ms | 68.5 MB | 0 B | 160 B | 1.71 ms |
| blob | peered | 100 | 285.39 µs | 5.0 KB | 0 | 0 ns | 0 B | -64.0 KB | 128 B | 2.83 ms |

