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
| noop | oahu | 764 ns | 1.10 µs | 892 ns | 1.00× |  |  | 0 | 200 |
| noop | peered | 54 ns | 78 ns | 60 ns | 0.07× |  |  | 0 | 200 |
| count | oahu | 1.88 µs | 1.95 µs | 1.89 µs | 1.00× |  |  | 0 | 200 |
| count | peered | 1.64 µs | 1.67 µs | 1.64 µs | 0.87× |  |  | 0 | 200 |
| status | oahu | 2.19 µs | 2.28 µs | 2.20 µs | 1.00× |  |  | 0 | 200 |
| status | peered-properties | 7.36 µs | 7.59 µs | 7.39 µs | 3.37× |  |  | 0 | 200 |
| status | peered-call | 1.94 µs | 1.97 µs | 1.94 µs | 0.89× |  |  | 0 | 200 |
| rows | oahu | 1.57 ms | 1.59 ms | 1.57 ms | 1.00× | 258.17 µs | 328.38 µs | 0 | 60 |
| rows | peered | 4.99 ms | 7.65 ms | 5.20 ms | 3.18× | 424.42 µs | 511.81 µs | 4 | 60 |
| document | oahu | 2.55 ms | 2.66 ms | 2.55 ms | 1.00× | 1.58 ms | 2.45 ms | 0 | 40 |
| document | peered | 1.25 ms | 1.36 ms | 1.22 ms | 0.49× | 10.64 ms | 11.82 ms | 0 | 40 |

What each case's calls cost in memory. A block's calls ran one after another with nothing collected by hand
between them; both sides were collected before it, and again after it, which the last column times.

| Case | Transport | Calls | Time, a call | C# allocated, a call | C# collections | C# paused | Footprint, highest over start | Footprint after collecting, over start | Malloc in use, highest over start | Collecting after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| noop | oahu | 20000 | 695 ns | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 741.29 µs |
| noop | peered | 20000 | 166 ns | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 630.71 µs |
| count | oahu | 20000 | 2.04 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 128 B | 739.08 µs |
| count | peered | 20000 | 1.75 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 598.29 µs |
| status | oahu | 20000 | 2.34 µs | 48 B | 0 | 0 ns | 0 B | 0 B | 48 B | 723.71 µs |
| status | peered-properties | 20000 | 7.52 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 64 B | 602.25 µs |
| status | peered-call | 20000 | 2.10 µs | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 579.38 µs |
| rows | oahu | 200 | 1.72 ms | 118.3 KB | 5, of which 1 of generation 1 and 0 of 2 | 2.13 ms | 80.0 KB | 64.0 KB | 1.1 KB | 1.11 ms |
| rows | peered | 200 | 5.53 ms | 403.4 KB | 19, of which 8 of generation 1 and 1 of 2 | 45.00 ms | 8.9 MB | 6.1 MB | 363.9 KB | 10.30 ms |
| rows | peered-kept | 200 | 5.80 ms | 552.3 KB | 21, of which 10 of generation 1 and 3 of 2 | 128.93 ms | 51.2 MB | 40.3 MB | 25.7 MB | 25.27 ms |
| document | oahu | 100 | 2.77 ms | 1.0 MB | 2, of which 2 of generation 1 and 2 of 2 | 2.05 ms | 55.0 MB | 1.0 MB | 160 B | 2.20 ms |
| document | peered | 100 | 1.28 ms | 0 B | 0 | 0 ns | 0 B | 0 B | 128 B | 2.04 ms |

