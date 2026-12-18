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
| noop | oahu | 766 ns | 1.10 µs | 911 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 56 ns | 81 ns | 62 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.91 µs | 2.07 µs | 1.92 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.61 µs | 1.64 µs | 1.62 µs | 0.85× |  |  | 0 | 200 |
| status | oahu | 2.22 µs | 2.26 µs | 2.23 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.37 µs | 7.51 µs | 7.39 µs | 3.32× |  |  | 0 | 200 |
| status | peered-call | 1.93 µs | 1.97 µs | 1.94 µs | 0.87× |  |  | 0 | 200 |
| rows | oahu | 1.57 ms | 1.59 ms | 1.57 ms | 1.00× | 257.81 µs | 330.08 µs | 0 | 60 |
| rows | peered | 5.10 ms | 7.77 ms | 5.29 ms | 3.26× | 424.58 µs | 511.83 µs | 4 | 60 |
| document | oahu | 2.54 ms | 2.62 ms | 2.55 ms | 1.00× | 1.57 ms | 2.44 ms | 0 | 40 |
| document | peered | 1.23 ms | 1.30 ms | 1.20 ms | 0.48× | 10.64 ms | 11.82 ms | 0 | 40 |
| blob | oahu | 250.12 µs | 294.08 µs | 256.81 µs | 1.00× | 99.04 µs |  | 0 | 40 |
| blob | peered | 132.73 µs | 148.25 µs | 134.61 µs | 0.53× | 99.04 µs |  | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 694 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 787.92 µs |
| noop | peered | 20000 | 156 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 512 B | 652.88 µs |
| count | oahu | 20000 | 2.04 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 732.71 µs |
| count | peered | 20000 | 1.75 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 599.25 µs |
| status | oahu | 20000 | 2.38 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 777.83 µs |
| status | peered-properties | 20000 | 7.57 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 670.88 µs |
| status | peered-call | 20000 | 2.07 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 623.96 µs |
| rows | oahu | 200 | 1.70 ms | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.09 ms | 192.0 KB | 16.0 KB | 13.0 KB | 1.07 ms |
| rows | peered | 200 | 5.54 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 44.38 ms | 8.9 MB | 6.1 MB | 369.0 KB | 10.20 ms |
| rows | peered-kept | 200 | 5.83 ms | 552.2 KB | 21, of which 10 of generation 1 and 3 of 2 | 129.72 ms | 58.9 MB | 40.3 MB | 25.6 MB | 25.59 ms |
| document | oahu | 100 | 2.76 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.87 ms | 69.0 MB | 1.1 MB | 160 B | 1.82 ms |
| document | peered | 100 | 1.27 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.05 ms |
| blob | oahu | 100 | 453.25 µs | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 1.72 ms | 68.5 MB | 0 B | 80 B | 1.79 ms |
| blob | peered | 100 | 280.93 µs | 5.0 KB | 0 | 0 ns | 0 B | -64.0 KB | 0 B | 2.85 ms |

