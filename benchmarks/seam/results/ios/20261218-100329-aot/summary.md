## iPhone12,8 iOS 27.2.1

- platform: ios
- runtime: .NET 11.0.0
- mono: False
- dynamicCodeSupported: False
- dynamicCodeCompiled: False
- driver: swift
- processors: 6
- checked, both models holding the same values after: noop, count, status, rows, document, memory

| Case | Transport | Median | 95th | Mean | Against Oahu | Read as UTF-8 | Read as UTF-16 | Collections | Samples |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 743 ns | 1.07 µs | 888 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 78 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.87 µs | 1.92 µs | 1.88 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.60 µs | 1.66 µs | 1.62 µs | 0.86× |  |  | 0 | 200 |
| status | oahu | 2.21 µs | 2.24 µs | 2.20 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.29 µs | 7.38 µs | 7.30 µs | 3.31× |  |  | 0 | 200 |
| status | peered-call | 1.92 µs | 1.96 µs | 1.93 µs | 0.87× |  |  | 0 | 200 |
| rows | oahu | 1.56 ms | 1.60 ms | 1.57 ms | 1.00× | 258.42 µs | 328.42 µs | 0 | 60 |
| rows | peered | 4.99 ms | 7.58 ms | 5.18 ms | 3.19× | 424.42 µs | 511.85 µs | 4 | 60 |
| document | oahu | 2.46 ms | 2.53 ms | 2.47 ms | 1.00× | 1.57 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.26 ms | 1.34 ms | 1.23 ms | 0.51× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 664 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 710.42 µs |
| noop | peered | 20000 | 166 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 586.04 µs |
| count | oahu | 20000 | 2.04 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 722.62 µs |
| count | peered | 20000 | 1.77 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 582.83 µs |
| status | oahu | 20000 | 2.34 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 686.75 µs |
| status | peered-properties | 20000 | 7.52 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 568.08 µs |
| status | peered-call | 20000 | 2.07 µs | 0 B | 0 | 0 ns | 0 B | -16.0 KB | 0 B | 609.17 µs |
| rows | oahu | 200 | 1.70 ms | 117.6 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.07 ms | 0 B | -16.0 KB | 12.0 KB | 1.07 ms |
| rows | peered | 200 | 5.53 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 45.11 ms | 9.2 MB | 6.3 MB | 366.4 KB | 10.43 ms |
| rows | peered-kept | 200 | 5.80 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 129.02 ms | 51.2 MB | 40.3 MB | 25.6 MB | 26.12 ms |
| document | oahu | 100 | 2.63 ms | 48 B | 0 | 0 ns | 0 B | 0 B | 0 B | 1.90 ms |
| document | peered | 100 | 1.29 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 0 B | 2.13 ms |

