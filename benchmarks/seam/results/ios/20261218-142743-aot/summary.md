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
| noop | oahu | 770 ns | 1.11 µs | 915 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 78 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.89 µs | 1.97 µs | 1.90 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.62 µs | 1.70 µs | 1.63 µs | 0.85× |  |  | 0 | 200 |
| status | oahu | 2.24 µs | 2.28 µs | 2.24 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.38 µs | 7.44 µs | 7.39 µs | 3.30× |  |  | 0 | 200 |
| status | peered-call | 1.96 µs | 1.97 µs | 1.96 µs | 0.87× |  |  | 0 | 200 |
| rows | oahu | 1.57 ms | 1.59 ms | 1.57 ms | 1.00× | 257.58 µs | 330.08 µs | 0 | 60 |
| rows | peered | 5.12 ms | 7.74 ms | 5.31 ms | 3.26× | 424.56 µs | 511.79 µs | 4 | 60 |
| document | oahu | 2.54 ms | 2.64 ms | 2.55 ms | 1.00× | 1.58 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.24 ms | 1.33 ms | 1.21 ms | 0.49× | 10.64 ms | 11.82 ms | 0 | 40 |
| blob | oahu | 252.12 µs | 332.17 µs | 264.86 µs | 1.00× | 98.83 µs |  | 0 | 40 |
| blob | peered | 132.31 µs | 142.38 µs | 133.33 µs | 0.52× | 99.02 µs |  | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 670 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 695.71 µs |
| noop | peered | 20000 | 155 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 640 B | 605.50 µs |
| count | oahu | 20000 | 2.04 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 754.79 µs |
| count | peered | 20000 | 1.76 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 574.33 µs |
| status | oahu | 20000 | 2.38 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 774.92 µs |
| status | peered-properties | 20000 | 7.54 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 611.00 µs |
| status | peered-call | 20000 | 2.09 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 612.88 µs |
| rows | oahu | 200 | 1.71 ms | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.08 ms | 208.0 KB | 80.0 KB | 11.7 KB | 1.21 ms |
| rows | peered | 200 | 5.57 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 44.47 ms | 8.9 MB | 6.0 MB | 363.1 KB | 10.31 ms |
| rows | peered-kept | 200 | 5.83 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 127.39 ms | 58.8 MB | 40.2 MB | 25.6 MB | 25.38 ms |
| document | oahu | 100 | 2.74 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.75 ms | 69.0 MB | 1.2 MB | 160 B | 1.82 ms |
| document | peered | 100 | 1.26 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.09 ms |
| blob | oahu | 100 | 454.12 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.69 ms | 68.5 MB | 0 B | 160 B | 1.77 ms |
| blob | peered | 100 | 280.04 µs | 5.0 KB | 0 | 0 ns | 0 B | -64.0 KB | 128 B | 2.81 ms |

